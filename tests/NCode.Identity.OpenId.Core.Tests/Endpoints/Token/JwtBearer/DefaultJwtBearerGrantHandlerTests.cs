// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Connections;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Commands;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Grants;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.JwtBearer;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Messages;
using NCode.Identity.OpenId.Authentication.ResourceServers;
using NCode.Identity.OpenId.Authentication.Tokens;
using NCode.Identity.OpenId.Authentication.Tokens.Models;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Environments;
using NCode.Identity.OpenId.Errors;
using NCode.Identity.OpenId.Exceptions;
using NCode.Identity.OpenId.Messages;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.PrincipalResolution;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Settings;
using NCode.Identity.Time;
using NCode.Jose.Replay;
using NCode.Mediator;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Endpoints.Token.JwtBearer;

public class DefaultJwtBearerGrantHandlerTests : BaseTests
{
    private const string TenantId = "tenant-1";
    private const string ClientId = "requester";
    private const string ConnectionId = "connection-1";
    private const string ConnectionName = "employees";
    private const string UpstreamIssuer = "https://upstream.test";
    private const string AssertionValue = "assertion.jwt";

    private static DateTimeOffset UtcNow { get; } = new(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
    private static long UtcNowSeconds { get; } = UtcNow.ToUnixTimeSeconds();
    private static TimeSpan MaxLifetime { get; } = TimeSpan.FromMinutes(5);
    private static TimeSpan ClockSkew { get; } = TimeSpan.FromMinutes(1);

    private FakeTimeProvider TimeProvider { get; } = new(UtcNow);
    private Mock<ITokenService> MockTokenService { get; }
    private Mock<IPresentedTokenValidator> MockPresentedTokenValidator { get; }
    private Mock<IPrincipalResolver> MockPrincipalResolver { get; }
    private Mock<IClientScopeService> MockClientScopeService { get; }
    private Mock<IReplayCache> MockReplayCache { get; }
    private List<string> CreatedErrorCodes { get; } = [];
    private DefaultJwtBearerGrantHandler Handler { get; }

    public DefaultJwtBearerGrantHandlerTests()
    {
        MockTokenService = CreateStrictMock<ITokenService>();
        MockPresentedTokenValidator = CreateStrictMock<IPresentedTokenValidator>();
        MockPrincipalResolver = CreateStrictMock<IPrincipalResolver>();
        MockClientScopeService = CreateStrictMock<IClientScopeService>();
        MockReplayCache = CreateStrictMock<IReplayCache>();
        Handler = new DefaultJwtBearerGrantHandler(
            TimeProvider,
            MockTokenService.Object,
            MockPresentedTokenValidator.Object,
            MockPrincipalResolver.Object,
            MockClientScopeService.Object,
            MockReplayCache.Object,
            NullLogger<DefaultJwtBearerGrantHandler>.Instance
        );
    }

    #region Scaffolding

    private static string CreatePayloadJson(
        long? issuedAt = null,
        long? expiresAt = null,
        string? jti = "jti-1",
        string? scope = null
    )
    {
        var iat = issuedAt ?? UtcNowSeconds - 10;
        var exp = expiresAt ?? iat + 300;
        var jtiMember = jti is null ? string.Empty : $$""","jti":"{{jti}}" """;
        var scopeMember = scope is null ? string.Empty : $$""","scope":"{{scope}}" """;
        return $$"""{"iss":"{{UpstreamIssuer}}","sub":"upstream-sub","iat":{{iat}},"exp":{{exp}}{{jtiMember}}{{scopeMember}}}""";
    }

    private ResolvedConnection CreateConnection() =>
        new()
        {
            Connection = new PersistedConnectionBuilder
            {
                ConnectionId = ConnectionId,
                Name = ConnectionName,
            }.BuildSignInProjection(),
            Strategy = CreateStrictMock<IConnectionStrategy>().Object,
            Settings = CreateStrictMock<IReadOnlySettingCollection>().Object,
        };

    // The steps of the handler in order, so a test names the last one its request reaches and the fixtures set up
    // only what the handler reads up to it.
    private enum Reach
    {
        PublicClientCheck,
        AssertionCheck,
        Validator,
        Payload,
        Subject,
        Resolved,
        Scopes,
        Issued,
    }

    private Mock<OpenIdContext> CreateContext(
        Reach reach,
        bool refuses = false,
        bool resolvesSubject = true
    )
    {
        var mockContext = CreateStrictMock<OpenIdContext>();

        if (refuses)
        {
            var mockErrorFactory = CreateLooseMock<IOpenIdErrorFactory>();
            var mockError = CreateLooseMock<IOpenIdError>();
            mockErrorFactory
                .Setup(x => x.Create(It.IsAny<string>()))
                .Callback((string errorCode) => CreatedErrorCodes.Add(errorCode))
                .Returns(mockError.Object)
                .Verifiable();
            mockContext.SetupGet(x => x.ErrorFactory).Returns(mockErrorFactory.Object).Verifiable();
        }

        if (reach >= Reach.Subject)
        {
            mockContext
                .Setup(x => x.GetSubjectId(It.IsAny<ClaimsPrincipal>()))
                .Returns(resolvesSubject ? "upstream-sub" : null)
                .Verifiable();
        }

        if (reach < Reach.Resolved)
        {
            return mockContext;
        }

        var mockMediator = CreateStrictMock<IMediator>();
        var mockTenant = CreateStrictMock<OpenIdTenant>();
        var mockEnvironment = CreateLooseMock<OpenIdEnvironment>();

        mockTenant.SetupGet(x => x.TenantId).Returns(TenantId).Verifiable();
        mockEnvironment
            .Setup(x => x.GetSubjectIdentity(It.IsAny<ClaimsPrincipal>()))
            .Returns((ClaimsPrincipal principal) => principal.Identities.First())
            .Verifiable();

        mockContext.SetupGet(x => x.Mediator).Returns(mockMediator.Object).Verifiable();
        mockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        mockContext.SetupGet(x => x.Environment).Returns(mockEnvironment.Object).Verifiable();
        mockContext
            .Setup(x => x.NormalizeSubjectId(It.IsAny<ClaimsPrincipal>(), "principal-1"))
            .Returns((ClaimsPrincipal subject, string _) => subject)
            .Verifiable();
        return mockContext;
    }

    private Mock<OpenIdClient> CreateClient(
        Reach reach,
        bool isConfidential = true,
        bool readsClientId = false
    )
    {
        var mockClient = CreateStrictMock<OpenIdClient>();
        mockClient.SetupGet(x => x.IsConfidential).Returns(isConfidential).Verifiable();

        if (reach >= Reach.Payload)
        {
            var mockSettings = CreateStrictMock<IReadOnlySettingCollection>();
            mockSettings
                .Setup(x => x.GetValue(OpenIdSettingKeys.JwtBearerAssertionMaxLifetime))
                .Returns(MaxLifetime)
                .Verifiable();
            if (reach >= Reach.Scopes)
            {
                mockSettings
                    .Setup(x => x.GetValue(OpenIdSettingKeys.ClockSkew))
                    .Returns(ClockSkew)
                    .Verifiable();
            }

            mockClient.SetupGet(x => x.Settings).Returns(mockSettings.Object).Verifiable();
        }

        if (readsClientId)
        {
            mockClient.SetupGet(x => x.ClientId).Returns(ClientId).Verifiable();
        }

        return mockClient;
    }

    private Mock<ITokenRequest> CreateTokenRequest(
        Reach reach,
        string? assertion = AssertionValue,
        List<string>? scopes = null
    )
    {
        var mockTokenRequest = CreateStrictMock<ITokenRequest>();
        mockTokenRequest.SetupGet(x => x.Assertion).Returns(assertion).Verifiable();
        if (reach >= Reach.Validator)
        {
            mockTokenRequest.SetupGet(x => x.Connection).Returns((string?)null).Verifiable();
        }

        if (reach >= Reach.Scopes)
        {
            mockTokenRequest.SetupGet(x => x.Scopes).Returns(scopes).Verifiable();
        }

        if (reach >= Reach.Issued)
        {
            mockTokenRequest.SetupGet(x => x.Resources).Returns((List<string>?)null).Verifiable();
        }

        return mockTokenRequest;
    }

    private void SetupValidatorSuccess(string payloadJson)
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "upstream-sub")]));
        var payload = JsonElement.Parse(payloadJson);
        var result = PresentedTokenValidationResult.Success(CreateConnection(), principal, payload);
        MockPresentedTokenValidator
            .Setup(x =>
                x.ValidateAsync(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<OpenIdClient>(),
                    AssertionValue,
                    OpenIdProtocol.TokenTypeIdentifiers.Jwt,
                    PresentedTokenUses.Assertion,
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(new ValueTask<PresentedTokenValidationResult>(result))
            .Verifiable();
    }

    private void SetupValidatorFailure()
    {
        var result = PresentedTokenValidationResult.Fail("signature", CreateConnection());
        MockPresentedTokenValidator
            .Setup(x =>
                x.ValidateAsync(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<OpenIdClient>(),
                    AssertionValue,
                    OpenIdProtocol.TokenTypeIdentifiers.Jwt,
                    PresentedTokenUses.Assertion,
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(new ValueTask<PresentedTokenValidationResult>(result))
            .Verifiable();
    }

    private void SetupPrincipalResolution() =>
        MockPrincipalResolver
            .Setup(x =>
                x.ResolvePrincipalIdAsync(
                    It.IsAny<OpenIdContext>(),
                    It.Is<ConnectionIdentity>(identity =>
                        identity.Connection.Connection.ConnectionId == ConnectionId
                        && identity.Subject == "upstream-sub"
                        && identity.Issuer == UpstreamIssuer
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(new ValueTask<string>("principal-1"))
            .Verifiable();

    private static void SetupSubjectValidation(Mock<OpenIdContext> mockContext) =>
        Mock.Get(mockContext.Object.Mediator)
            .Setup(x =>
                x.SendAsync(
                    It.IsAny<ValidateTokenGrantCommand<JwtBearerGrant>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

    private void SetupAllowedScopes(params string[] allowedScopes) =>
        MockClientScopeService
            .Setup(x => x.GetAllowedScopesAsync(TenantId, ClientId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(allowedScopes)
            .Verifiable();

    private void SetupReplay(
        bool recorded,
        Action<string, string, DateTimeOffset>? capture = null
    ) =>
        MockReplayCache
            .Setup(x =>
                x.TryAddAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (string tenantId, string key, DateTimeOffset expires, CancellationToken _) =>
                    capture?.Invoke(tenantId, key, expires)
            )
            .Returns(new ValueTask<bool>(recorded))
            .Verifiable();

    private void SetupAccessToken(Action<CreateSecurityTokenRequest> capture)
    {
        var token = new SecurityToken
        {
            TokenType = OpenIdProtocol.TokenTypes.Bearer,
            TokenValue = "access-token-value",
            TokenLifetime = new TimePeriod { StartTime = UtcNow, EndTime = UtcNow.AddHours(1) },
        };
        MockTokenService
            .Setup(x =>
                x.CreateAccessTokenAsync(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<OpenIdClient>(),
                    It.IsAny<CreateSecurityTokenRequest>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (
                    OpenIdContext _,
                    OpenIdClient _,
                    CreateSecurityTokenRequest request,
                    CancellationToken _
                ) => capture(request)
            )
            .Returns(new ValueTask<SecurityToken>(token))
            .Verifiable();
    }

    private ValueTask<IOpenIdResponse> HandleAsync(
        Mock<OpenIdContext> mockContext,
        Mock<OpenIdClient> mockClient,
        Mock<ITokenRequest> mockTokenRequest,
        CancellationToken cancellationToken = default
    ) =>
        Handler.HandleAsync(
            mockContext.Object,
            mockClient.Object,
            mockTokenRequest.Object,
            ProofOfPossessionBinding.Unbound,
            cancellationToken
        );

    private void AssertIsInvalidGrant(IOpenIdResponse response)
    {
        Assert.IsAssignableFrom<IOpenIdError>(response);
        var errorCode = Assert.Single(CreatedErrorCodes);
        Assert.Equal(OpenIdProtocol.ErrorCodes.InvalidGrant, errorCode);
    }

    #endregion

    #region HandleAsync Tests

    [Fact]
    public async Task HandleAsync_WhenTheAssertionIsValid_IssuesAnAccessTokenForThePresentedSubject()
    {
        var mockContext = CreateContext(Reach.Issued);
        var mockClient = CreateClient(Reach.Issued, readsClientId: true);
        var mockTokenRequest = CreateTokenRequest(Reach.Issued, scopes: ["read"]);
        SetupValidatorSuccess(CreatePayloadJson());
        SetupPrincipalResolution();
        SetupSubjectValidation(mockContext);
        SetupAllowedScopes("read", "write");

        string? replayPartition = null;
        string? replayKey = null;
        DateTimeOffset? replayExpires = null;
        SetupReplay(
            recorded: true,
            (partition, key, expires) =>
            {
                replayPartition = partition;
                replayKey = key;
                replayExpires = expires;
            }
        );

        CreateSecurityTokenRequest? issued = null;
        SetupAccessToken(request => issued = request);

        var response = await HandleAsync(mockContext, mockClient, mockTokenRequest);

        var tokenResponse = Assert.IsType<TokenResponse>(response);
        Assert.Equal("access-token-value", tokenResponse.AccessToken);
        Assert.Equal(TimeSpan.FromHours(1), tokenResponse.ExpiresIn);

        Assert.NotNull(issued);
        var request = issued.Value;
        Assert.Equal(OpenIdProtocol.GrantTypes.JwtBearer, request.GrantType);
        Assert.Equal(["read"], request.EffectiveScopes);
        Assert.NotNull(request.ExtraPayloadClaims);
        Assert.Equal(true, request.ExtraPayloadClaims[ConnectionClaimTypes.Presented]);
        var subjectAuthentication = request.SubjectAuthentication;
        Assert.NotNull(subjectAuthentication);
        var authentication = subjectAuthentication.Value;
        Assert.Equal(UtcNow.AddSeconds(-10), authentication.AuthenticationProperties.IssuedUtc);
        var connectionClaims = authentication.Subject.FindAll(ConnectionClaimTypes.Connection);
        var connectionClaim = Assert.Single(connectionClaims);
        Assert.Equal(ConnectionId, connectionClaim.Value);

        // The assertion is recorded until it can no longer be accepted: its exp plus the client's clock skew.
        Assert.Equal(TenantId, replayPartition);
        Assert.Equal(
            ReplayKey.Create("jwt-bearer-assertion-jti", UpstreamIssuer, "jti-1"),
            replayKey
        );
        Assert.Equal(UtcNow.AddSeconds(-10).AddSeconds(300) + ClockSkew, replayExpires);
    }

    [Fact]
    public async Task HandleAsync_WhenTheClientIsPublic_ReturnsInvalidGrant()
    {
        var mockContext = CreateContext(Reach.PublicClientCheck, refuses: true);
        var mockClient = CreateClient(Reach.PublicClientCheck, isConfidential: false);
        var mockTokenRequest = CreateStrictMock<ITokenRequest>();

        var response = await HandleAsync(mockContext, mockClient, mockTokenRequest);

        AssertIsInvalidGrant(response);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task HandleAsync_WhenTheAssertionIsMissing_ReturnsInvalidGrant(string? assertion)
    {
        var mockContext = CreateContext(Reach.AssertionCheck, refuses: true);
        var mockClient = CreateClient(Reach.AssertionCheck);
        var mockTokenRequest = CreateTokenRequest(Reach.AssertionCheck, assertion);

        var response = await HandleAsync(mockContext, mockClient, mockTokenRequest);

        AssertIsInvalidGrant(response);
    }

    [Fact]
    public async Task HandleAsync_WhenTheValidatorRefusesTheAssertion_ReturnsInvalidGrant()
    {
        var mockContext = CreateContext(Reach.Validator, refuses: true);
        var mockClient = CreateClient(Reach.Validator);
        var mockTokenRequest = CreateTokenRequest(Reach.Validator);
        SetupValidatorFailure();

        var response = await HandleAsync(mockContext, mockClient, mockTokenRequest);

        AssertIsInvalidGrant(response);
    }

    [Fact]
    public async Task HandleAsync_WhenTheLifetimeExceedsTheClientsCeiling_ReturnsInvalidGrant()
    {
        var mockContext = CreateContext(Reach.Payload, refuses: true);
        var mockClient = CreateClient(Reach.Payload);
        var mockTokenRequest = CreateTokenRequest(Reach.Payload);
        var issuedAt = UtcNowSeconds - 10;
        SetupValidatorSuccess(CreatePayloadJson(issuedAt, expiresAt: issuedAt + 301));

        var response = await HandleAsync(mockContext, mockClient, mockTokenRequest);

        AssertIsInvalidGrant(response);
    }

    [Fact]
    public async Task HandleAsync_WhenTheAssertionHasNoJti_ReturnsInvalidGrant()
    {
        var mockContext = CreateContext(Reach.Payload, refuses: true);
        var mockClient = CreateClient(Reach.Payload);
        var mockTokenRequest = CreateTokenRequest(Reach.Payload);
        SetupValidatorSuccess(CreatePayloadJson(jti: null));

        var response = await HandleAsync(mockContext, mockClient, mockTokenRequest);

        AssertIsInvalidGrant(response);
    }

    [Fact]
    public async Task HandleAsync_WhenTheAssertionHasBeenPresentedBefore_ReturnsInvalidGrantWithoutIssuing()
    {
        var mockContext = CreateContext(Reach.Scopes, refuses: true);
        var mockClient = CreateClient(Reach.Scopes, readsClientId: true);
        var mockTokenRequest = CreateTokenRequest(Reach.Scopes, scopes: ["read"]);
        SetupValidatorSuccess(CreatePayloadJson());
        SetupPrincipalResolution();
        SetupSubjectValidation(mockContext);
        SetupAllowedScopes("read");
        SetupReplay(recorded: false);

        var response = await HandleAsync(mockContext, mockClient, mockTokenRequest);

        AssertIsInvalidGrant(response);
    }

    [Fact]
    public async Task HandleAsync_WhenRefused_LeavesTheAssertionUnspent()
    {
        var mockContext = CreateContext(Reach.Resolved);
        var mockClient = CreateClient(Reach.Resolved);
        var mockTokenRequest = CreateTokenRequest(Reach.Resolved);
        SetupValidatorSuccess(CreatePayloadJson());
        SetupPrincipalResolution();

        // The subject's validation refuses the assertion after every check of the assertion itself has passed.
        var mockError = CreateLooseMock<IOpenIdError>();
        Mock.Get(mockContext.Object.Mediator)
            .Setup(x =>
                x.SendAsync(
                    It.IsAny<ValidateTokenGrantCommand<JwtBearerGrant>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new OpenIdException(mockError.Object))
            .Verifiable();

        await Assert.ThrowsAsync<OpenIdException>(async () =>
            await HandleAsync(mockContext, mockClient, mockTokenRequest)
        );

        MockReplayCache.Verify(
            x =>
                x.TryAddAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task HandleAsync_WhenTheSubjectCannotBeRead_ReturnsInvalidGrantWithoutSpendingTheAssertion()
    {
        var mockContext = CreateContext(Reach.Subject, refuses: true, resolvesSubject: false);
        var mockClient = CreateClient(Reach.Subject);
        var mockTokenRequest = CreateTokenRequest(Reach.Subject);
        SetupValidatorSuccess(CreatePayloadJson());

        var response = await HandleAsync(mockContext, mockClient, mockTokenRequest);

        AssertIsInvalidGrant(response);
    }

    [Fact]
    public async Task HandleAsync_WhenTheAssertionNamesScopes_NarrowsTheRequestedScopesToThem()
    {
        var mockContext = CreateContext(Reach.Issued);
        var mockClient = CreateClient(Reach.Issued, readsClientId: true);
        var mockTokenRequest = CreateTokenRequest(Reach.Issued, scopes: ["read", "write", "admin"]);
        SetupValidatorSuccess(CreatePayloadJson(scope: "read write unknown"));
        SetupPrincipalResolution();
        SetupSubjectValidation(mockContext);
        // The client is not allowed 'write', so the request keeps only what both the client and the assertion allow.
        SetupAllowedScopes("read", "admin");
        SetupReplay(recorded: true);
        CreateSecurityTokenRequest? issued = null;
        SetupAccessToken(request => issued = request);

        await HandleAsync(mockContext, mockClient, mockTokenRequest);

        Assert.NotNull(issued);
        Assert.Equal(["read"], issued.Value.EffectiveScopes);
    }

    [Fact]
    public async Task HandleAsync_WhenTheRequestNamesNoScopes_TakesTheAssertionsScopesTheClientIsAllowed()
    {
        var mockContext = CreateContext(Reach.Issued);
        var mockClient = CreateClient(Reach.Issued, readsClientId: true);
        var mockTokenRequest = CreateTokenRequest(Reach.Issued);
        SetupValidatorSuccess(CreatePayloadJson(scope: "read write"));
        SetupPrincipalResolution();
        SetupSubjectValidation(mockContext);
        SetupAllowedScopes("write");
        SetupReplay(recorded: true);
        CreateSecurityTokenRequest? issued = null;
        SetupAccessToken(request => issued = request);

        await HandleAsync(mockContext, mockClient, mockTokenRequest);

        Assert.NotNull(issued);
        Assert.Equal(["write"], issued.Value.EffectiveScopes);
    }

    #endregion
}
