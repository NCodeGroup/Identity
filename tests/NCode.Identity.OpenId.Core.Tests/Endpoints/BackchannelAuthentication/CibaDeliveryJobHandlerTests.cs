// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Testing;
using Moq;
using Moq.Protected;
using NCode.Identity.Dispatch;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Endpoints.BackchannelAuthentication.Delivery;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Ciba;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Grants;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Messages;
using NCode.Identity.OpenId.Authentication.Logging;
using NCode.Identity.OpenId.Authentication.OutboundHttp;
using NCode.Identity.OpenId.Authentication.Persistence;
using NCode.Identity.OpenId.Authentication.Tokens.Models;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Core.Tests.OutboundHttp;
using NCode.Identity.OpenId.Persistence.Tenants;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Endpoints.BackchannelAuthentication;

public class CibaDeliveryJobHandlerTests : BaseTests
{
    private const string TenantId = "tenant-1";
    private const string AuthReqId = "auth-req-id";
    private const string NotificationToken = "notify-token";
    private const string Endpoint = "https://client.test/ciba";

    private Mock<IHttpClientFactory> MockHttpClientFactory { get; }
    private Mock<IAmbientTenantAccessor> MockAmbientTenantAccessor { get; }
    private Mock<IOpenIdContextFactory> MockOpenIdContextFactory { get; }
    private Mock<IPersistedGrantService> MockPersistedGrantService { get; }
    private Mock<IOpenIdClientResolver> MockClientResolver { get; }
    private Mock<ICibaTokenResponseService> MockTokenResponseService { get; }
    private PersistedGrant<CibaGrant>? StoredGrant { get; set; }
    private PersistedGrantId PushGrantId { get; set; }
    private ServiceProvider RootServiceProvider { get; }
    private RecordingHttpMessageHandler Handler { get; }
    private FakeLogger<CibaDeliveryJobHandler> Logger { get; } = new();
    private CibaDeliveryJobHandler Subject { get; }

    public CibaDeliveryJobHandlerTests()
    {
        MockHttpClientFactory = CreateStrictMock<IHttpClientFactory>();
        Handler = new RecordingHttpMessageHandler();
        MockAmbientTenantAccessor = CreateStrictMock<IAmbientTenantAccessor>();
        MockOpenIdContextFactory = CreateStrictMock<IOpenIdContextFactory>();
        MockPersistedGrantService = CreateStrictMock<IPersistedGrantService>();
        MockClientResolver = CreateStrictMock<IOpenIdClientResolver>();
        MockTokenResponseService = CreateStrictMock<ICibaTokenResponseService>();
        RootServiceProvider = new ServiceCollection().BuildServiceProvider();
        Subject = new CibaDeliveryJobHandler(
            MockHttpClientFactory.Object,
            RootServiceProvider.GetRequiredService<IServiceScopeFactory>(),
            MockAmbientTenantAccessor.Object,
            MockOpenIdContextFactory.Object,
            MockPersistedGrantService.Object,
            MockClientResolver.Object,
            MockTokenResponseService.Object,
            TimeProvider.System,
            Logger
        );
    }

    private sealed class RecordingHttpMessageHandler(HttpStatusCode statusCode = HttpStatusCode.OK)
        : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }
        public string? RequestBody { get; private set; }
        public string? Authorization { get; private set; }

        public void Reset() => RequestBody = null;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            RequestUri = request.RequestUri;
            Authorization = request.Headers.Authorization?.ToString();
            RequestBody = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(statusCode);
        }
    }

    private sealed class DelayingHttpMessageHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private sealed class ThrowingHttpMessageHandler(Exception exception) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) => Task.FromException<HttpResponseMessage>(exception);
    }

    private void SetupHttpClient() =>
        MockHttpClientFactory
            .Setup(x => x.CreateClient(GuardedHttpClient.Name))
            .Returns(new HttpClient(Handler))
            .Verifiable();

    private static DispatchContext Context() =>
        new()
        {
            DispatchId = Guid.NewGuid(),
            Attempt = 1,
            MaxAttempts = 5,
        };

    private static CibaDeliveryJob CreatePingJob(string endpointUrl = Endpoint) =>
        new()
        {
            DeliveryMode = OpenIdProtocol.BackchannelTokenDeliveryModes.Ping,
            TenantId = TenantId,
            ClientId = "client-1",
            EndpointUrl = endpointUrl,
            ClientNotificationToken = NotificationToken,
            AuthReqId = AuthReqId,
        };

    private void AssertDeliveryFailedReason(string reason)
    {
        var record = Assert.Single(
            Logger.Collector.GetSnapshot(),
            r => r.Id.Id == EventIds.CibaDeliveryFailed
        );
        Assert.Equal(reason, record.GetStructuredStateValue("Reason"));
        Assert.DoesNotContain(NotificationToken, record.Message);
    }

    #region HandleAsync Tests

    [Fact]
    public async Task HandleAsync_WhenTheResponseHasABody_DoesNotReadIt()
    {
        MockHttpClientFactory
            .Setup(x => x.CreateClient(GuardedHttpClient.Name))
            .Returns(new HttpClient(new UnreadableBodyHttpMessageHandler()))
            .Verifiable();

        var job = new CibaDeliveryJob
        {
            DeliveryMode = OpenIdProtocol.BackchannelTokenDeliveryModes.Ping,
            TenantId = TenantId,
            ClientId = "client-1",
            EndpointUrl = Endpoint,
            ClientNotificationToken = NotificationToken,
            AuthReqId = AuthReqId,
        };

        await Subject.HandleAsync(job, Context(), CancellationToken.None);
    }

    [Fact]
    public async Task HandleAsync_WhenPing_PostsAuthReqIdWithBearerToken()
    {
        SetupHttpClient();

        var job = new CibaDeliveryJob
        {
            DeliveryMode = OpenIdProtocol.BackchannelTokenDeliveryModes.Ping,
            TenantId = TenantId,
            ClientId = "client-1",
            EndpointUrl = Endpoint,
            ClientNotificationToken = NotificationToken,
            AuthReqId = AuthReqId,
        };

        await Subject.HandleAsync(job, Context(), CancellationToken.None);

        Assert.Equal(new Uri(Endpoint), Handler.RequestUri);
        Assert.Equal($"Bearer {NotificationToken}", Handler.Authorization);

        var jsonElement = JsonElement.Parse(Handler.RequestBody!);
        var root = jsonElement;
        Assert.Equal(AuthReqId, root.GetProperty(OpenIdProtocol.Parameters.AuthReqId).GetString());
        Assert.False(root.TryGetProperty(OpenIdProtocol.Parameters.AccessToken, out _));
    }

    private static CibaDeliveryJob CreatePushJob() =>
        new()
        {
            DeliveryMode = OpenIdProtocol.BackchannelTokenDeliveryModes.Push,
            TenantId = TenantId,
            ClientId = "client-1",
            EndpointUrl = Endpoint,
            ClientNotificationToken = NotificationToken,
            AuthReqId = AuthReqId,
        };

    private Mock<OpenIdContext> SetupPushContext(
        PersistedGrantStatus? grantStatus,
        string payloadStatus = DeviceAuthorizationStatus.Approved,
        int runs = 1
    )
    {
        var mockContext = CreateStrictMock<OpenIdContext>();
        mockContext
            .Protected()
            .Setup<ValueTask>("DisposeAsyncCore")
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var mockTenantScope = CreateStrictMock<IDisposable>();
        mockTenantScope.Setup(x => x.Dispose()).Verifiable(Times.Exactly(runs));
        var tenantScope = mockTenantScope.Object;
        MockAmbientTenantAccessor
            .Setup(x => x.BeginScope(TenantId))
            .Returns(tenantScope)
            .Verifiable(Times.Exactly(runs));
        MockOpenIdContextFactory
            .Setup(x =>
                x.CreateForBackgroundAsync(
                    It.IsAny<IServiceProvider>(),
                    TenantId,
                    CancellationToken.None
                )
            )
            .ReturnsAsync(mockContext.Object)
            .Verifiable(Times.Exactly(runs));

        var grantId = new PersistedGrantId
        {
            TenantId = TenantId,
            GrantType = OpenIdConstants.PersistedGrantTypes.Ciba,
            HashedKey = AuthReqId,
        };
        PushGrantId = grantId;
        MockPersistedGrantService
            .Setup(x =>
                x.CreateGrantId(TenantId, OpenIdConstants.PersistedGrantTypes.Ciba, AuthReqId)
            )
            .Returns(grantId)
            .Verifiable();

        StoredGrant = grantStatus is null
            ? null
            : new PersistedGrant<CibaGrant>
            {
                Status = grantStatus.Value,
                TenantId = TenantId,
                ClientId = "client-1",
                SubjectId = null,
                SessionId = null,
                Payload = new CibaGrant
                {
                    ClientId = "client-1",
                    Scopes = ["api"],
                    Status = payloadStatus,
                    DeliveryMode = OpenIdProtocol.BackchannelTokenDeliveryModes.Push,
                },
            };
        MockPersistedGrantService
            .Setup(x =>
                x.GetOrDefaultAsync<CibaGrant>(mockContext.Object, grantId, CancellationToken.None)
            )
            .Returns(() => new ValueTask<PersistedGrant<CibaGrant>?>(StoredGrant))
            .Verifiable();

        return mockContext;
    }

    private void SetupRedemption(Mock<OpenIdContext> mockContext, PersistedGrantId grantId)
    {
        MockPersistedGrantService
            .Setup(x =>
                x.UpdatePayloadIncludingExpiredAsync(
                    mockContext.Object,
                    grantId,
                    It.IsAny<Func<PersistedGrant<CibaGrant>, PersistedGrantUpdate<CibaGrant>?>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                (
                    OpenIdContext _,
                    PersistedGrantId _,
                    Func<PersistedGrant<CibaGrant>, PersistedGrantUpdate<CibaGrant>?> update,
                    CancellationToken _
                ) =>
                {
                    if (StoredGrant is not { } stored || update(stored) is not { } change)
                        return new ValueTask<bool>(false);

                    StoredGrant = stored with { Payload = change.Payload };
                    return new ValueTask<bool>(true);
                }
            )
            .Verifiable();
    }

    private Mock<OpenIdClient> SetupPushClient(Mock<OpenIdContext> mockContext)
    {
        var mockClient = CreateStrictMock<OpenIdClient>();
        var resolvedClient = new ValueTask<OpenIdClient?>(mockClient.Object);
        SetupRedemption(mockContext, PushGrantId);
        MockClientResolver
            .Setup(x =>
                x.ResolveClientOrDefaultAsync(
                    mockContext.Object,
                    "client-1",
                    CancellationToken.None
                )
            )
            .Returns(resolvedClient)
            .Verifiable();
        return mockClient;
    }

    [Fact]
    public async Task HandleAsync_WhenPush_IssuesAndPostsTheTokenResponse()
    {
        SetupHttpClient();
        var mockContext = SetupPushContext(PersistedGrantStatus.Active);
        var mockClient = SetupPushClient(mockContext);

        var mockTokenResponse = CreateStrictMock<ITokenResponse>();
        mockTokenResponse.SetupGet(x => x.AccessToken).Returns("access-token-value").Verifiable();
        mockTokenResponse
            .SetupGet(x => x.TokenType)
            .Returns(OpenIdProtocol.TokenTypes.Bearer)
            .Verifiable();
        mockTokenResponse.SetupGet(x => x.ExpiresIn).Returns(TimeSpan.FromHours(1)).Verifiable();
        mockTokenResponse.SetupGet(x => x.RefreshToken).Returns("refresh-token-value").Verifiable();
        mockTokenResponse
            .SetupGet(x => x.RefreshTokenExpiresIn)
            .Returns(TimeSpan.FromDays(30))
            .Verifiable();
        mockTokenResponse.SetupGet(x => x.IdToken).Returns("id-token-value").Verifiable();
        mockTokenResponse.SetupGet(x => x.Scopes).Returns(["openid", "api"]).Verifiable();

        var tokenResponse = new ValueTask<ITokenResponse>(mockTokenResponse.Object);
        MockTokenResponseService
            .Setup(x =>
                x.CreateTokenResponseAsync(
                    mockContext.Object,
                    mockClient.Object,
                    It.IsAny<CibaGrant>(),
                    ProofOfPossessionBinding.Unbound,
                    CancellationToken.None
                )
            )
            .Returns(tokenResponse)
            .Verifiable(Times.Once);

        await Subject.HandleAsync(CreatePushJob(), Context(), CancellationToken.None);

        var root = JsonElement.Parse(Handler.RequestBody!);
        Assert.Equal(AuthReqId, root.GetProperty(OpenIdProtocol.Parameters.AuthReqId).GetString());
        Assert.Equal(
            "access-token-value",
            root.GetProperty(OpenIdProtocol.Parameters.AccessToken).GetString()
        );
        Assert.Equal(
            OpenIdProtocol.TokenTypes.Bearer,
            root.GetProperty(OpenIdProtocol.Parameters.TokenType).GetString()
        );
        Assert.Equal(3600, root.GetProperty(OpenIdProtocol.Parameters.ExpiresIn).GetInt64());
        Assert.Equal(
            "refresh-token-value",
            root.GetProperty(OpenIdProtocol.Parameters.RefreshToken).GetString()
        );
        Assert.Equal(
            2_592_000,
            root.GetProperty(OpenIdProtocol.Parameters.RefreshTokenExpiresIn).GetInt64()
        );
        Assert.Equal(
            "id-token-value",
            root.GetProperty(OpenIdProtocol.Parameters.IdToken).GetString()
        );
        Assert.Equal("openid api", root.GetProperty(OpenIdProtocol.Parameters.Scope).GetString());
    }

    private Mock<ITokenResponse> CreateMinimalTokenResponse()
    {
        var mockTokenResponse = CreateStrictMock<ITokenResponse>();
        mockTokenResponse.SetupGet(x => x.AccessToken).Returns("access-token-value").Verifiable();
        mockTokenResponse
            .SetupGet(x => x.TokenType)
            .Returns(OpenIdProtocol.TokenTypes.Bearer)
            .Verifiable();
        mockTokenResponse.SetupGet(x => x.ExpiresIn).Returns((TimeSpan?)null).Verifiable();
        mockTokenResponse.SetupGet(x => x.RefreshToken).Returns((string?)null).Verifiable();
        mockTokenResponse
            .SetupGet(x => x.RefreshTokenExpiresIn)
            .Returns((TimeSpan?)null)
            .Verifiable();
        mockTokenResponse.SetupGet(x => x.IdToken).Returns((string?)null).Verifiable();
        mockTokenResponse.SetupGet(x => x.Scopes).Returns((List<string>?)null).Verifiable();
        return mockTokenResponse;
    }

    private Mock<ITokenResponse> SetupMinimalTokenResponse(
        Mock<OpenIdContext> mockContext,
        Mock<OpenIdClient> mockClient,
        Times times
    )
    {
        var mockTokenResponse = CreateMinimalTokenResponse();
        var tokenResponse = new ValueTask<ITokenResponse>(mockTokenResponse.Object);

        MockTokenResponseService
            .Setup(x =>
                x.CreateTokenResponseAsync(
                    mockContext.Object,
                    mockClient.Object,
                    It.IsAny<CibaGrant>(),
                    ProofOfPossessionBinding.Unbound,
                    CancellationToken.None
                )
            )
            .Returns(tokenResponse)
            .Verifiable(times);

        return mockTokenResponse;
    }

    [Fact]
    public async Task HandleAsync_WhenPushAndTheApprovedRequestExpired_IssuesAndPostsTheTokens()
    {
        SetupHttpClient();
        var mockContext = SetupPushContext(PersistedGrantStatus.Expired);
        var mockClient = SetupPushClient(mockContext);
        SetupMinimalTokenResponse(mockContext, mockClient, Times.Once());

        await Subject.HandleAsync(CreatePushJob(), Context(), CancellationToken.None);

        var root = JsonElement.Parse(Handler.RequestBody!);
        Assert.Equal(
            "access-token-value",
            root.GetProperty(OpenIdProtocol.Parameters.AccessToken).GetString()
        );
        Assert.Equal(DeviceAuthorizationStatus.Redeemed, StoredGrant?.Payload.Status);
    }

    [Fact]
    public async Task HandleAsync_WhenPushRunsTwiceForOneApproval_IssuesTheTokensOnce()
    {
        SetupHttpClient();
        var mockContext = SetupPushContext(
            PersistedGrantStatus.Active,
            DeviceAuthorizationStatus.Approved,
            runs: 2
        );
        var mockClient = SetupPushClient(mockContext);
        SetupMinimalTokenResponse(mockContext, mockClient, Times.Once());

        await Subject.HandleAsync(CreatePushJob(), Context(), CancellationToken.None);
        Handler.Reset();
        await Subject.HandleAsync(CreatePushJob(), Context(), CancellationToken.None);

        Assert.Null(Handler.RequestBody);
        AssertPushSkipped("already_redeemed");
    }

    [Fact]
    public async Task HandleAsync_WhenPushAndTheTokensCannotBeMinted_RestoresTheApprovalSoTheRetryDelivers()
    {
        SetupHttpClient();
        var mockContext = SetupPushContext(
            PersistedGrantStatus.Active,
            DeviceAuthorizationStatus.Approved,
            runs: 2
        );
        var mockClient = SetupPushClient(mockContext);
        var mockTokenResponse = CreateMinimalTokenResponse();
        var tokenResponse = new ValueTask<ITokenResponse>(mockTokenResponse.Object);
        var failure = new InvalidOperationException("The signing key is unavailable.");
        var attempts = 0;
        MockTokenResponseService
            .Setup(x =>
                x.CreateTokenResponseAsync(
                    mockContext.Object,
                    mockClient.Object,
                    It.IsAny<CibaGrant>(),
                    ProofOfPossessionBinding.Unbound,
                    CancellationToken.None
                )
            )
            .Returns(() => attempts++ == 0 ? throw failure : tokenResponse)
            .Verifiable(Times.Exactly(2));

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Subject.HandleAsync(CreatePushJob(), Context(), CancellationToken.None).AsTask()
        );

        Assert.Same(failure, thrown);
        Assert.Equal(DeviceAuthorizationStatus.Approved, StoredGrant?.Payload.Status);
        Assert.Null(Handler.RequestBody);

        await Subject.HandleAsync(CreatePushJob(), Context(), CancellationToken.None);

        var root = JsonElement.Parse(Handler.RequestBody!);
        Assert.Equal(
            "access-token-value",
            root.GetProperty(OpenIdProtocol.Parameters.AccessToken).GetString()
        );
        Assert.Equal(DeviceAuthorizationStatus.Redeemed, StoredGrant?.Payload.Status);
    }

    [Fact]
    public async Task HandleAsync_WhenPushAndTheTokensCannotBeMintedAndTheRestoreFails_ThrowsTheMintFailureAndLogsTheRestore()
    {
        var mockContext = SetupPushContext(
            PersistedGrantStatus.Active,
            DeviceAuthorizationStatus.Approved
        );
        var mockClient = SetupPushClient(mockContext);
        var failure = new InvalidOperationException("The signing key is unavailable.");
        var restoreFailure = new TimeoutException("The store is unavailable.");
        MockTokenResponseService
            .Setup(x =>
                x.CreateTokenResponseAsync(
                    mockContext.Object,
                    mockClient.Object,
                    It.IsAny<CibaGrant>(),
                    ProofOfPossessionBinding.Unbound,
                    CancellationToken.None
                )
            )
            .Returns(() => throw failure)
            .Verifiable();
        var updates = 0;
        MockPersistedGrantService
            .Setup(x =>
                x.UpdatePayloadIncludingExpiredAsync(
                    mockContext.Object,
                    PushGrantId,
                    It.IsAny<Func<PersistedGrant<CibaGrant>, PersistedGrantUpdate<CibaGrant>?>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(() => updates++ == 0 ? new ValueTask<bool>(true) : throw restoreFailure)
            .Verifiable(Times.Exactly(2));

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Subject.HandleAsync(CreatePushJob(), Context(), CancellationToken.None).AsTask()
        );

        Assert.Same(failure, thrown);
        var record = Assert.Single(
            Logger.Collector.GetSnapshot(),
            r => r.Id.Id == EventIds.CibaPushApprovalRestoreFailed
        );
        Assert.Same(restoreFailure, record.Exception);
        Assert.Equal("client-1", record.GetStructuredStateValue("ClientId"));
        Assert.Equal(AuthReqId, record.GetStructuredStateValue("AuthReqId"));
    }

    [Fact]
    public async Task HandleAsync_WhenPushAndThePostFailsAfterTheTokensWereMinted_MintsNothingOnTheRetry()
    {
        var errorHandler = new RecordingHttpMessageHandler(HttpStatusCode.ServiceUnavailable);
        var errorClient = new HttpClient(errorHandler);
        MockHttpClientFactory
            .Setup(x => x.CreateClient(GuardedHttpClient.Name))
            .Returns(errorClient)
            .Verifiable();
        var mockContext = SetupPushContext(
            PersistedGrantStatus.Active,
            DeviceAuthorizationStatus.Approved,
            runs: 2
        );
        var mockClient = SetupPushClient(mockContext);
        SetupMinimalTokenResponse(mockContext, mockClient, Times.Once());

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            Subject.HandleAsync(CreatePushJob(), Context(), CancellationToken.None).AsTask()
        );
        await Subject.HandleAsync(CreatePushJob(), Context(), CancellationToken.None);

        Assert.Equal(DeviceAuthorizationStatus.Redeemed, StoredGrant?.Payload.Status);
        AssertPushSkipped("already_redeemed");
    }

    [Fact]
    public async Task HandleAsync_WhenPushAndTheGrantIsRevoked_IssuesNoTokensAndLogsTheSkip()
    {
        SetupPushContext(PersistedGrantStatus.Revoked);

        await Subject.HandleAsync(CreatePushJob(), Context(), CancellationToken.None);

        Assert.Null(Handler.RequestBody);
        AssertPushSkipped("grant_revoked");
    }

    private void AssertPushSkipped(string reason)
    {
        var record = Assert.Single(
            Logger.Collector.GetSnapshot(),
            r => r.Id.Id == EventIds.CibaPushDeliverySkipped
        );
        Assert.Equal(reason, record.GetStructuredStateValue("Reason"));
    }

    [Fact]
    public async Task HandleAsync_WhenPushAndTheRequestIsNoLongerApproved_IssuesNoTokensAndPostsNothing()
    {
        SetupPushContext(PersistedGrantStatus.Active, DeviceAuthorizationStatus.Denied);

        await Subject.HandleAsync(CreatePushJob(), Context(), CancellationToken.None);

        Assert.Null(Handler.RequestBody);
        AssertPushSkipped("not_approved");
    }

    [Fact]
    public async Task HandleAsync_WhenPushAndTheGrantIsGone_IssuesNoTokensAndPostsNothing()
    {
        SetupPushContext(grantStatus: null);

        await Subject.HandleAsync(CreatePushJob(), Context(), CancellationToken.None);

        Assert.Null(Handler.RequestBody);
        AssertPushSkipped("grant_unavailable");
    }

    [Fact]
    public async Task HandleAsync_WhenPushAndTheClientNoLongerResolves_IssuesNoTokensAndPostsNothing()
    {
        var mockContext = SetupPushContext(PersistedGrantStatus.Active);
        var noClient = new ValueTask<OpenIdClient?>((OpenIdClient?)null);
        MockClientResolver
            .Setup(x =>
                x.ResolveClientOrDefaultAsync(
                    mockContext.Object,
                    "client-1",
                    CancellationToken.None
                )
            )
            .Returns(noClient)
            .Verifiable();

        await Subject.HandleAsync(CreatePushJob(), Context(), CancellationToken.None);

        Assert.Null(Handler.RequestBody);
    }

    [Fact]
    public async Task HandleAsync_WhenPushError_PostsTheErrorPayload()
    {
        SetupHttpClient();

        var job = new CibaDeliveryJob
        {
            DeliveryMode = OpenIdProtocol.BackchannelTokenDeliveryModes.Push,
            TenantId = TenantId,
            ClientId = "client-1",
            EndpointUrl = Endpoint,
            ClientNotificationToken = NotificationToken,
            AuthReqId = AuthReqId,
            Error = OpenIdProtocol.ErrorCodes.AccessDenied,
        };

        await Subject.HandleAsync(job, Context(), CancellationToken.None);

        var jsonElement = JsonElement.Parse(Handler.RequestBody!);
        var root = jsonElement;
        Assert.Equal(AuthReqId, root.GetProperty(OpenIdProtocol.Parameters.AuthReqId).GetString());
        Assert.Equal(
            OpenIdProtocol.ErrorCodes.AccessDenied,
            root.GetProperty(OpenIdProtocol.Parameters.ErrorCode).GetString()
        );
        Assert.False(root.TryGetProperty(OpenIdProtocol.Parameters.AccessToken, out _));
    }

    [Fact]
    public async Task HandleAsync_WhenEndpointReturnsError_Throws()
    {
        var errorHandler = new RecordingHttpMessageHandler(HttpStatusCode.ServiceUnavailable);
        MockHttpClientFactory
            .Setup(x => x.CreateClient(It.IsAny<string>()))
            .Returns(new HttpClient(errorHandler))
            .Verifiable();

        var job = new CibaDeliveryJob
        {
            DeliveryMode = OpenIdProtocol.BackchannelTokenDeliveryModes.Ping,
            TenantId = TenantId,
            ClientId = "client-1",
            EndpointUrl = Endpoint,
            ClientNotificationToken = NotificationToken,
            AuthReqId = AuthReqId,
        };

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            Subject.HandleAsync(job, Context(), CancellationToken.None).AsTask()
        );
    }

    [Fact]
    public async Task HandleAsync_WhenEndpointReturnsError_LogsHttpStatus()
    {
        var errorHandler = new RecordingHttpMessageHandler(HttpStatusCode.ServiceUnavailable);
        MockHttpClientFactory
            .Setup(x => x.CreateClient(GuardedHttpClient.Name))
            .Returns(new HttpClient(errorHandler))
            .Verifiable();

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            Subject.HandleAsync(CreatePingJob(), Context(), CancellationToken.None).AsTask()
        );

        AssertDeliveryFailedReason("http_status");
    }

    [Fact]
    public async Task HandleAsync_WhenTheSendFailsWithAnIOException_LogsConnectionAndRethrows()
    {
        var failure = new IOException("The connection was reset.");
        MockHttpClientFactory
            .Setup(x => x.CreateClient(GuardedHttpClient.Name))
            .Returns(new HttpClient(new ThrowingHttpMessageHandler(failure)))
            .Verifiable();

        var thrown = await Assert.ThrowsAsync<IOException>(() =>
            Subject.HandleAsync(CreatePingJob(), Context(), CancellationToken.None).AsTask()
        );

        Assert.Same(failure, thrown);
        AssertDeliveryFailedReason("connection");
    }

    [Fact]
    public async Task HandleAsync_WhenTheHostResolvesToARefusedAddress_LogsBlockedAddress()
    {
        using var handler = new SocketsHttpHandler
        {
            ConnectCallback = new DefaultOutboundHttpForgeryGuard([]).ConnectAsync,
        };
        MockHttpClientFactory
            .Setup(x => x.CreateClient(GuardedHttpClient.Name))
            .Returns(new HttpClient(handler, disposeHandler: false))
            .Verifiable();

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            Subject
                .HandleAsync(
                    CreatePingJob("https://10.0.0.5/ciba"),
                    Context(),
                    CancellationToken.None
                )
                .AsTask()
        );

        AssertDeliveryFailedReason("blocked_address");
    }

    [Fact]
    public async Task HandleAsync_WhenTheCallerCancels_ThrowsWithoutAFailureLog()
    {
        MockHttpClientFactory
            .Setup(x => x.CreateClient(GuardedHttpClient.Name))
            .Returns(new HttpClient(new DelayingHttpMessageHandler()))
            .Verifiable();
        using var cts = new CancellationTokenSource();
        cts.CancelAfter(50);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Subject.HandleAsync(CreatePingJob(), Context(), cts.Token).AsTask()
        );

        Assert.DoesNotContain(
            Logger.Collector.GetSnapshot(),
            r => r.Id.Id == EventIds.CibaDeliveryFailed
        );
    }

    #endregion
}
