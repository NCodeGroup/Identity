// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Primitives;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Buffers;
using NCode.Identity.Cryptography;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Endpoints.PushedAuthorization;
using NCode.Identity.OpenId.Authentication.Endpoints.PushedAuthorization.Grants;
using NCode.Identity.OpenId.Authentication.Logging;
using NCode.Identity.OpenId.Authentication.Messages;
using NCode.Identity.OpenId.Authentication.Persistence;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Errors;
using NCode.Identity.OpenId.Exceptions;
using NCode.Identity.OpenId.Messages;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Settings;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Endpoints.PushedAuthorization;

public class DefaultPushedAuthorizationRequestServiceTests : BaseTests
{
    private const string TenantId = "tenant-1";
    private const string ClientId = "client-1";
    private const string Reference = "par-reference-value";

    private static DateTimeOffset UtcNow { get; } =
        DateTimeOffset.Parse("2026-01-01T00:00:00Z", CultureInfo.InvariantCulture);

    private FakeTimeProvider TimeProvider { get; } = new(UtcNow);
    private FakeLogger<DefaultPushedAuthorizationRequestService> Logger { get; } = new();
    private Mock<ICryptoService> MockCryptoService { get; }
    private Mock<IPersistedGrantService> MockPersistedGrantService { get; }
    private DefaultPushedAuthorizationRequestService Service { get; }

    public DefaultPushedAuthorizationRequestServiceTests()
    {
        MockCryptoService = CreateStrictMock<ICryptoService>();
        MockPersistedGrantService = CreateStrictMock<IPersistedGrantService>();
        Service = new DefaultPushedAuthorizationRequestService(
            TimeProvider,
            MockCryptoService.Object,
            MockPersistedGrantService.Object,
            Logger
        );
    }

    private static IRequestValues CreateRequestValues(Dictionary<string, StringValues> values) =>
        new RequestValuesUsingForm(new FormCollection(values));

    #region StoreAsync

    [Fact]
    public async Task StoreAsync_WhenValid_PersistsRequestAndReturnsRequestUri()
    {
        var mockContext = CreateStrictMock<OpenIdContext>();
        var mockClient = CreateStrictMock<OpenIdClient>();
        var mockTenant = CreateStrictMock<OpenIdTenant>();
        var mockSettings = CreateStrictMock<IReadOnlySettingCollection>();

        mockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        mockTenant.SetupGet(x => x.TenantId).Returns(TenantId).Verifiable();
        mockClient.SetupGet(x => x.Settings).Returns(mockSettings.Object).Verifiable();
        mockClient.SetupGet(x => x.ClientId).Returns(ClientId).Verifiable();

        mockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.PushedAuthorizationRequestLifetime))
            .Returns(TimeSpan.FromSeconds(90))
            .Verifiable();

        MockCryptoService
            .Setup(x => x.GenerateKey(32, BinaryTextFormat.Base64UrlStrict))
            .Returns(Reference)
            .Verifiable();

        MockPersistedGrantService
            .Setup(x =>
                x.CreateGrantId(
                    TenantId,
                    OpenIdConstants.PersistedGrantTypes.PushedAuthorizationRequest,
                    Reference
                )
            )
            .Returns(
                new PersistedGrantId
                {
                    TenantId = TenantId,
                    GrantType = OpenIdConstants.PersistedGrantTypes.PushedAuthorizationRequest,
                    HashedKey = Reference,
                }
            )
            .Verifiable();

        PushedAuthorizationGrant? capturedPayload = null;
        MockPersistedGrantService
            .Setup(x =>
                x.AddAsync(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<PersistedGrantId>(),
                    It.IsAny<PersistedGrant<PushedAuthorizationGrant>>(),
                    UtcNow,
                    TimeSpan.FromSeconds(90),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (
                    OpenIdContext _,
                    PersistedGrantId _,
                    PersistedGrant<PushedAuthorizationGrant> grant,
                    DateTimeOffset _,
                    TimeSpan? _,
                    CancellationToken _
                ) => capturedPayload = grant.Payload
            )
            .ReturnsAsync(Reference)
            .Verifiable();

        var requestValues = CreateRequestValues(
            new Dictionary<string, StringValues>
            {
                ["client_id"] = ClientId,
                ["response_type"] = "code",
                ["scope"] = "openid",
                ["client_secret"] = "super-secret",
            }
        );

        var result = await Service.StoreAsync(
            mockContext.Object,
            mockClient.Object,
            requestValues,
            CancellationToken.None
        );

        Assert.Equal(
            OpenIdProtocol.PushedAuthorizationRequestUriPrefix + Reference,
            result.RequestUri
        );
        Assert.Equal(90, result.ExpiresIn);

        Assert.NotNull(capturedPayload);
        Assert.Equal(ClientId, capturedPayload.Value.ClientId);
        Assert.True(capturedPayload.Value.Parameters.ContainsKey("response_type"));
        Assert.True(capturedPayload.Value.Parameters.ContainsKey("scope"));
        // Client-authentication secrets must never be persisted as part of the pushed request.
        Assert.False(capturedPayload.Value.Parameters.ContainsKey("client_secret"));
    }

    #endregion

    #region ReadAsync

    [Fact]
    public async Task ReadAsync_WhenValid_ReturnsReplayedParameters()
    {
        var mockContext = CreateStrictMock<OpenIdContext>();
        var mockClient = CreateStrictMock<OpenIdClient>();
        var mockTenant = CreateStrictMock<OpenIdTenant>();

        mockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        mockTenant.SetupGet(x => x.TenantId).Returns(TenantId).Verifiable();
        mockClient.SetupGet(x => x.ClientId).Returns(ClientId).Verifiable();

        MockPersistedGrantService
            .Setup(x =>
                x.CreateGrantId(
                    TenantId,
                    OpenIdConstants.PersistedGrantTypes.PushedAuthorizationRequest,
                    Reference
                )
            )
            .Returns(
                new PersistedGrantId
                {
                    TenantId = TenantId,
                    GrantType = OpenIdConstants.PersistedGrantTypes.PushedAuthorizationRequest,
                    HashedKey = Reference,
                }
            )
            .Verifiable();

        MockPersistedGrantService
            .Setup(x =>
                x.GetOrDefaultAsync<PushedAuthorizationGrant>(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<PersistedGrantId>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new PersistedGrant<PushedAuthorizationGrant>
                {
                    Status = PersistedGrantStatus.Active,
                    TenantId = TenantId,
                    ClientId = ClientId,
                    SubjectId = null,
                    SessionId = null,
                    Payload = new PushedAuthorizationGrant
                    {
                        ClientId = ClientId,
                        Parameters = new Dictionary<string, IReadOnlyList<string>>
                        {
                            ["response_type"] = ["code"],
                            ["scope"] = ["openid"],
                        },
                    },
                }
            )
            .Verifiable();

        var requestUri = OpenIdProtocol.PushedAuthorizationRequestUriPrefix + Reference;

        var result = await Service.ReadAsync(
            mockContext.Object,
            mockClient.Object,
            requestUri,
            CancellationToken.None
        );

        Assert.Equal(RequestValuesSourceTypes.PushedAuthorizationRequest, result.SourceType);
        Assert.True(result.TryGetValue("response_type", out var responseType));
        Assert.Equal("code", responseType.ToString());
        Assert.True(result.TryGetValue("scope", out var scope));
        Assert.Equal("openid", scope.ToString());
    }

    [Fact]
    public async Task ReadAsync_WhenRequestUriNotPushed_ThrowsInvalidRequestUri()
    {
        var (mockContext, capturedCode) = CreateErrorScaffold();
        var mockClient = CreateStrictMock<OpenIdClient>();

        await Assert.ThrowsAsync<OpenIdException>(() =>
            Service
                .ReadAsync(
                    mockContext.Object,
                    mockClient.Object,
                    "https://client.example/request.jwt",
                    CancellationToken.None
                )
                .AsTask()
        );

        Assert.Equal(OpenIdProtocol.ErrorCodes.InvalidRequestUri, capturedCode.Value);
    }

    [Fact]
    public async Task ReadAsync_WhenGrantNotFound_ThrowsInvalidRequestUri()
    {
        var (mockContext, capturedCode) = CreateErrorScaffold();
        var mockClient = CreateStrictMock<OpenIdClient>();
        var mockTenant = CreateStrictMock<OpenIdTenant>();

        mockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        mockTenant.SetupGet(x => x.TenantId).Returns(TenantId).Verifiable();

        MockPersistedGrantService
            .Setup(x =>
                x.CreateGrantId(
                    TenantId,
                    OpenIdConstants.PersistedGrantTypes.PushedAuthorizationRequest,
                    Reference
                )
            )
            .Returns(
                new PersistedGrantId
                {
                    TenantId = TenantId,
                    GrantType = OpenIdConstants.PersistedGrantTypes.PushedAuthorizationRequest,
                    HashedKey = Reference,
                }
            )
            .Verifiable();

        MockPersistedGrantService
            .Setup(x =>
                x.GetOrDefaultAsync<PushedAuthorizationGrant>(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<PersistedGrantId>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync((PersistedGrant<PushedAuthorizationGrant>?)null)
            .Verifiable();

        await Assert.ThrowsAsync<OpenIdException>(() =>
            Service
                .ReadAsync(
                    mockContext.Object,
                    mockClient.Object,
                    OpenIdProtocol.PushedAuthorizationRequestUriPrefix + Reference,
                    CancellationToken.None
                )
                .AsTask()
        );

        Assert.Equal(OpenIdProtocol.ErrorCodes.InvalidRequestUri, capturedCode.Value);
        Assert.Empty(Logger.Collector.GetSnapshot());
    }

    [Fact]
    public async Task ReadAsync_WhenClientMismatch_ThrowsInvalidRequestUri()
    {
        var (mockContext, capturedCode) = CreateErrorScaffold();
        var mockClient = CreateStrictMock<OpenIdClient>();
        var mockTenant = CreateStrictMock<OpenIdTenant>();

        mockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        mockTenant.SetupGet(x => x.TenantId).Returns(TenantId).Verifiable();
        mockClient.SetupGet(x => x.ClientId).Returns("other-client").Verifiable();

        MockPersistedGrantService
            .Setup(x =>
                x.CreateGrantId(
                    TenantId,
                    OpenIdConstants.PersistedGrantTypes.PushedAuthorizationRequest,
                    Reference
                )
            )
            .Returns(
                new PersistedGrantId
                {
                    TenantId = TenantId,
                    GrantType = OpenIdConstants.PersistedGrantTypes.PushedAuthorizationRequest,
                    HashedKey = Reference,
                }
            )
            .Verifiable();

        MockPersistedGrantService
            .Setup(x =>
                x.GetOrDefaultAsync<PushedAuthorizationGrant>(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<PersistedGrantId>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new PersistedGrant<PushedAuthorizationGrant>
                {
                    Status = PersistedGrantStatus.Active,
                    TenantId = TenantId,
                    ClientId = ClientId,
                    SubjectId = null,
                    SessionId = null,
                    Payload = new PushedAuthorizationGrant
                    {
                        ClientId = ClientId,
                        Parameters = new Dictionary<string, IReadOnlyList<string>>
                        {
                            ["scope"] = ["openid"],
                        },
                    },
                }
            )
            .Verifiable();

        await Assert.ThrowsAsync<OpenIdException>(() =>
            Service
                .ReadAsync(
                    mockContext.Object,
                    mockClient.Object,
                    OpenIdProtocol.PushedAuthorizationRequestUriPrefix + Reference,
                    CancellationToken.None
                )
                .AsTask()
        );

        Assert.Equal(OpenIdProtocol.ErrorCodes.InvalidRequestUri, capturedCode.Value);
    }

    [Fact]
    public async Task ReadAsync_WhenGrantIsRevoked_ThrowsInvalidRequestUri()
    {
        var (mockContext, capturedCode) = CreateErrorScaffold();
        var mockClient = CreateStrictMock<OpenIdClient>();
        var mockTenant = CreateStrictMock<OpenIdTenant>();

        mockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        mockTenant.SetupGet(x => x.TenantId).Returns(TenantId).Verifiable();

        MockPersistedGrantService
            .Setup(x =>
                x.CreateGrantId(
                    TenantId,
                    OpenIdConstants.PersistedGrantTypes.PushedAuthorizationRequest,
                    Reference
                )
            )
            .Returns(
                new PersistedGrantId
                {
                    TenantId = TenantId,
                    GrantType = OpenIdConstants.PersistedGrantTypes.PushedAuthorizationRequest,
                    HashedKey = Reference,
                }
            )
            .Verifiable();

        mockClient.SetupGet(x => x.ClientId).Returns(ClientId).Verifiable();

        // An authorization was issued from the pushed request, which revoked it.
        MockPersistedGrantService
            .Setup(x =>
                x.GetOrDefaultAsync<PushedAuthorizationGrant>(
                    It.IsAny<OpenIdContext>(),
                    It.IsAny<PersistedGrantId>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new PersistedGrant<PushedAuthorizationGrant>
                {
                    Status = PersistedGrantStatus.Revoked,
                    TenantId = TenantId,
                    ClientId = ClientId,
                    SubjectId = null,
                    SessionId = null,
                    Payload = new PushedAuthorizationGrant
                    {
                        ClientId = ClientId,
                        Parameters = new Dictionary<string, IReadOnlyList<string>>
                        {
                            ["scope"] = ["openid"],
                        },
                    },
                }
            )
            .Verifiable();

        await Assert.ThrowsAsync<OpenIdException>(() =>
            Service
                .ReadAsync(
                    mockContext.Object,
                    mockClient.Object,
                    OpenIdProtocol.PushedAuthorizationRequestUriPrefix + Reference,
                    CancellationToken.None
                )
                .AsTask()
        );

        Assert.Equal(OpenIdProtocol.ErrorCodes.InvalidRequestUri, capturedCode.Value);
        var record = Assert.Single(Logger.Collector.GetSnapshot());
        Assert.Equal(EventIds.PushedAuthorizationRequestReused, record.Id.Id);
        Assert.Equal(LogLevel.Warning, record.Level);
        Assert.Contains(
            record.StructuredState ?? [],
            x => x is { Key: "ClientId", Value: ClientId }
        );
        Assert.Contains(
            record.StructuredState ?? [],
            x => x is { Key: "TenantId", Value: TenantId }
        );
    }

    #endregion

    #region CompleteAsync

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CompleteAsync_Always_RevokesTheGrantAndReportsWhetherThisCallDid(bool revoked)
    {
        var mockContext = CreateStrictMock<OpenIdContext>();
        var mockTenant = CreateStrictMock<OpenIdTenant>();
        var grantId = new PersistedGrantId
        {
            TenantId = TenantId,
            GrantType = OpenIdConstants.PersistedGrantTypes.PushedAuthorizationRequest,
            HashedKey = Reference,
        };

        mockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        mockTenant.SetupGet(x => x.TenantId).Returns(TenantId).Verifiable();
        MockPersistedGrantService
            .Setup(x =>
                x.CreateGrantId(
                    TenantId,
                    OpenIdConstants.PersistedGrantTypes.PushedAuthorizationRequest,
                    Reference
                )
            )
            .Returns(grantId)
            .Verifiable();
        MockPersistedGrantService
            .Setup(x =>
                x.SetRevokedOnceAsync(
                    mockContext.Object,
                    grantId,
                    UtcNow,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(revoked)
            .Verifiable();

        var result = await Service.CompleteAsync(
            mockContext.Object,
            OpenIdProtocol.PushedAuthorizationRequestUriPrefix + Reference,
            CancellationToken.None
        );

        Assert.Equal(revoked, result);
    }

    [Fact]
    public async Task CompleteAsync_WhenRequestUriNotPushed_ThrowsInvalidRequestUri()
    {
        var (mockContext, capturedCode) = CreateErrorScaffold();

        await Assert.ThrowsAsync<OpenIdException>(() =>
            Service
                .CompleteAsync(
                    mockContext.Object,
                    "https://client.example/request.jwt",
                    CancellationToken.None
                )
                .AsTask()
        );

        Assert.Equal(OpenIdProtocol.ErrorCodes.InvalidRequestUri, capturedCode.Value);
    }

    #endregion

    private (Mock<OpenIdContext> context, StrongBox<string?> capturedCode) CreateErrorScaffold()
    {
        var mockContext = CreateStrictMock<OpenIdContext>();
        var mockErrorFactory = CreateLooseMock<IOpenIdErrorFactory>();
        var mockError = CreateLooseMock<IOpenIdError>();
        var capturedCode = new StrongBox<string?>(null);

        mockContext.SetupGet(x => x.ErrorFactory).Returns(mockErrorFactory.Object).Verifiable();
        mockErrorFactory
            .Setup(x => x.Create(It.IsAny<string>()))
            .Callback<string>(code => capturedCode.Value = code)
            .Returns(mockError.Object);

        return (mockContext, capturedCode);
    }
}
