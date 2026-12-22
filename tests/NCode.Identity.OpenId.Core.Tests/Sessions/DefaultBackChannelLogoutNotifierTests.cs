// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Identity.Dispatch;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Logging;
using NCode.Identity.OpenId.Authentication.Sessions;
using NCode.Identity.OpenId.Authentication.Subject;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Exceptions;
using NCode.Identity.OpenId.Messages;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Settings;
using NCode.Jose;
using NCode.Jose.Algorithms;
using NCode.Jose.Credentials;
using NCode.Jwt.Issuance;
using NCode.Jwt.Profiles;
using NCode.Secrets.Keys;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Sessions;

public class DefaultBackChannelLogoutNotifierTests : BaseTests
{
    private const string Issuer = "https://op.example";
    private const string ClientId = "client-1";
    private const string SubjectId = "subject-1";
    private const string SessionId = "sid-1";
    private const string LogoutUri = "https://rp.example/backchannel-logout";
    private const string LogoutToken = "header.payload.signature";

    private static DateTimeOffset UtcNow { get; } =
        DateTimeOffset.Parse("2026-01-01T00:00:00Z", CultureInfo.InvariantCulture);

    private FakeTimeProvider TimeProvider { get; } = new(UtcNow);
    private Mock<IClientJwtCredentialSelector> MockClientJwtCredentialSelector { get; }
    private Mock<IJwtIssuer> MockJwtIssuer { get; }
    private Mock<ISubjectIdentifierService> MockSubjectIdentifierService { get; }
    private Mock<IJobDispatcher> MockJobDispatcher { get; }
    private Mock<ILogger<DefaultBackChannelLogoutNotifier>> MockLogger { get; }
    private DefaultBackChannelLogoutNotifier Notifier { get; }

    private BackChannelLogoutDeliveryJob? CapturedJob { get; set; }

    public DefaultBackChannelLogoutNotifierTests()
    {
        MockClientJwtCredentialSelector = CreateStrictMock<IClientJwtCredentialSelector>();
        MockJwtIssuer = CreateStrictMock<IJwtIssuer>();
        MockSubjectIdentifierService = CreateStrictMock<ISubjectIdentifierService>();
        MockJobDispatcher = CreateStrictMock<IJobDispatcher>();
        MockLogger = CreateStrictMock<ILogger<DefaultBackChannelLogoutNotifier>>();

        Notifier = new DefaultBackChannelLogoutNotifier(
            TimeProvider,
            MockClientJwtCredentialSelector.Object,
            MockJwtIssuer.Object,
            MockSubjectIdentifierService.Object,
            MockJobDispatcher.Object,
            MockLogger.Object
        );
    }

    #region Scaffolding

    private Mock<OpenIdContext> CreateContext(
        bool supported = true,
        bool sessionSupported = true,
        bool issuesToken = false
    )
    {
        var mockContext = CreateStrictMock<OpenIdContext>();
        var mockTenant = CreateStrictMock<OpenIdTenant>();
        var mockSettingsProvider = CreateStrictMock<IReadOnlySettingCollectionProvider>();
        var mockTenantSettings = CreateLooseMock<IReadOnlySettingCollection>();

        mockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        // Only a notification that issues a logout token reads the issuer.
        if (issuesToken)
        {
            mockTenant.SetupGet(x => x.Issuer).Returns(Issuer).Verifiable();
        }

        mockTenant
            .SetupGet(x => x.SettingsProvider)
            .Returns(mockSettingsProvider.Object)
            .Verifiable();
        mockSettingsProvider
            .SetupGet(x => x.Collection)
            .Returns(mockTenantSettings.Object)
            .Verifiable();
        mockTenantSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.BackChannelLogoutSupported))
            .Returns(supported);
        mockTenantSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.BackChannelLogoutSessionSupported))
            .Returns(sessionSupported);

        return mockContext;
    }

    private Mock<OpenIdClient> CreateClient(string? backChannelLogoutUri)
    {
        var mockClient = CreateStrictMock<OpenIdClient>();
        var mockSettings = CreateStrictMock<IReadOnlySettingCollection>();

        mockClient.SetupGet(x => x.Settings).Returns(mockSettings.Object).Verifiable();
        mockSettings
            .Setup(x =>
                x.TryGetValue(OpenIdSettingKeys.BackChannelLogoutUri, out backChannelLogoutUri)
            )
            .Returns(!string.IsNullOrEmpty(backChannelLogoutUri))
            .Verifiable();

        return mockClient;
    }

    private static void SetupClientId(Mock<OpenIdClient> mockClient) =>
        mockClient.SetupGet(x => x.ClientId).Returns(ClientId).Verifiable();

    private JoseSigningCredentials CreateSigningCredentials() =>
        new(CreateLooseMock<SecretKey>().Object, CreateLooseMock<SignatureAlgorithm>().Object);

    private void SetupCredentials(
        Mock<OpenIdContext> mockContext,
        Mock<OpenIdClient> mockClient,
        ClientJwtCredentials credentials
    ) =>
        MockClientJwtCredentialSelector
            .Setup(x =>
                x.SelectCredentialsAsync(
                    mockContext.Object,
                    mockClient.Object,
                    ClientJwtProtectionSettings.IdToken,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(credentials)
            .Verifiable();

    private void SetupTokenGeneration(JwtIssuanceParameters[] captured) =>
        MockJwtIssuer
            .Setup(x =>
                x.IssueAsync(It.IsAny<JwtIssuanceParameters>(), It.IsAny<CancellationToken>())
            )
            .Callback(
                (JwtIssuanceParameters parameters, CancellationToken _) => captured[0] = parameters
            )
            .ReturnsAsync(LogoutToken)
            .Verifiable();

    private void SetupDispatch() =>
        MockJobDispatcher
            .Setup(x =>
                x.DispatchAsync(
                    It.IsAny<BackChannelLogoutDeliveryJob>(),
                    It.IsAny<DispatchOptions?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (BackChannelLogoutDeliveryJob job, DispatchOptions? _, CancellationToken _) =>
                    CapturedJob = job
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

    private void SetupNotProtectedWarning(Exception? exception)
    {
        MockLogger.Setup(x => x.IsEnabled(LogLevel.Warning)).Returns(true).Verifiable();
        MockLogger
            .Setup(x =>
                x.Log(
                    LogLevel.Warning,
                    It.Is<EventId>(eventId =>
                        eventId.Id == EventIds.BackChannelLogoutTokenNotProtected
                    ),
                    It.IsAny<It.IsAnyType>(),
                    exception,
                    It.IsAny<Func<It.IsAnyType, Exception?, string>>()
                )
            )
            .Verifiable();
    }

    private async ValueTask<JwtIssuanceParameters> IssueSessionLogoutTokenAsync(
        CancellationToken cancellationToken
    )
    {
        var mockContext = CreateContext(issuesToken: true);
        var mockClient = CreateClient(LogoutUri);
        SetupClientId(mockClient);
        var signingCredentials = CreateSigningCredentials();
        var credentials = new ClientJwtCredentials(signingCredentials, null);
        SetupCredentials(mockContext, mockClient, credentials);
        var captured = new JwtIssuanceParameters[1];
        SetupTokenGeneration(captured);
        SetupDispatch();

        await Notifier.NotifyAsync(
            mockContext.Object,
            mockClient.Object,
            subjectId: null,
            SessionId,
            cancellationToken
        );

        return captured[0];
    }

    #endregion

    #region NotifyAsync Tests

    [Fact]
    public async Task NotifyAsync_WhenConfigured_DispatchesSignedLogoutTokenDeliveryJob()
    {
        var mockContext = CreateContext(issuesToken: true);
        var mockClient = CreateClient(LogoutUri);
        SetupClientId(mockClient);
        SetupCredentials(
            mockContext,
            mockClient,
            new ClientJwtCredentials(CreateSigningCredentials(), null)
        );
        MockSubjectIdentifierService
            .Setup(x => x.ProjectSubjectId(mockContext.Object, mockClient.Object, SubjectId))
            .Returns("pairwise-sub")
            .Verifiable();
        var captured = new JwtIssuanceParameters[1];
        SetupTokenGeneration(captured);
        SetupDispatch();

        await Notifier.NotifyAsync(
            mockContext.Object,
            mockClient.Object,
            SubjectId,
            SessionId,
            CancellationToken.None
        );

        Assert.Equal(LogoutUri, CapturedJob?.LogoutUri);
        Assert.Equal(ClientId, CapturedJob?.ClientId);
        Assert.Equal(LogoutToken, CapturedJob?.LogoutToken);

        var parameters = captured[0];
        Assert.Equal(JoseTokenTypes.LogoutJwt, parameters.TokenType);
        Assert.Null(parameters.EncryptionCredentials);
        Assert.Null(parameters.ExtraEncryptionHeaderClaims);
        Assert.Equal(Issuer, parameters.Issuer);
        Assert.Equal(ClientId, Assert.Single(parameters.Audiences));
        Assert.NotNull(parameters.ExtraPayloadClaims);
        // the logout_token carries the projected (pairwise) subject, not the raw principal id
        Assert.Equal("pairwise-sub", parameters.ExtraPayloadClaims[JoseClaimNames.Payload.Sub]);
        Assert.Equal(SessionId, parameters.ExtraPayloadClaims[JoseClaimNames.Payload.Sid]);
    }

    [Fact]
    public async Task NotifyAsync_WhenConfigured_IssuesATwoMinuteTokenWithoutNbf()
    {
        var expectedExpires = UtcNow.AddMinutes(2);

        var parameters = await IssueSessionLogoutTokenAsync(CancellationToken.None);

        // 'iat' is the time the token is built and 'exp' two minutes later, and the issuer adds no 'nbf' (OpenID
        // Connect Back-Channel Logout 1.0 §2.4).
        Assert.False(parameters.EnsureTokenLifetime);
        Assert.Equal(UtcNow, parameters.IssuedAt);
        Assert.Equal(expectedExpires, parameters.Expires);
        Assert.Null(parameters.NotBefore);
    }

    [Fact]
    public async Task NotifyAsync_WhenConfigured_WritesAFreshJtiForEachToken()
    {
        var firstParameters = await IssueSessionLogoutTokenAsync(CancellationToken.None);
        var secondParameters = await IssueSessionLogoutTokenAsync(CancellationToken.None);

        var firstClaims = firstParameters.ExtraPayloadClaims;
        Assert.NotNull(firstClaims);
        var secondClaims = secondParameters.ExtraPayloadClaims;
        Assert.NotNull(secondClaims);
        var firstJtiClaim = firstClaims[JoseClaimNames.Payload.Jti];
        var firstJti = Assert.IsType<string>(firstJtiClaim);
        var secondJtiClaim = secondClaims[JoseClaimNames.Payload.Jti];
        var secondJti = Assert.IsType<string>(secondJtiClaim);
        Assert.NotEmpty(firstJti);
        Assert.NotEqual(firstJti, secondJti);
    }

    [Fact]
    public async Task NotifyAsync_WhenConfigured_WritesTheBackChannelLogoutEvent()
    {
        var parameters = await IssueSessionLogoutTokenAsync(CancellationToken.None);

        var claims = parameters.ExtraPayloadClaims;
        Assert.NotNull(claims);
        var eventsClaim = claims[JoseClaimNames.Payload.Events];
        var events = Assert.IsType<Dictionary<string, object>>(eventsClaim);
        var eventEntry = Assert.Single(events);
        Assert.Equal(SecurityEventTypes.BackChannelLogout, eventEntry.Key);
    }

    [Fact]
    public async Task NotifyAsync_WhenThereIsNoSubject_IssuesALogoutTokenWithoutSub()
    {
        var parameters = await IssueSessionLogoutTokenAsync(CancellationToken.None);

        var claims = parameters.ExtraPayloadClaims;
        Assert.NotNull(claims);
        var hasSubject = claims.ContainsKey(JoseClaimNames.Payload.Sub);
        Assert.False(hasSubject);
    }

    [Fact]
    public async Task NotifyAsync_WhenConfigured_IssuesALogoutTokenWithoutNonce()
    {
        var parameters = await IssueSessionLogoutTokenAsync(CancellationToken.None);

        // A logout token carries no 'nonce', so it can't pass for an ID token (OpenID Connect Back-Channel Logout 1.0
        // §2.4).
        var claims = parameters.ExtraPayloadClaims;
        Assert.NotNull(claims);
        var hasNonce = claims.ContainsKey(JoseClaimNames.Payload.Nonce);
        Assert.False(hasNonce);
    }

    [Fact]
    public async Task NotifyAsync_WhenNoBackChannelUri_DoesNothing()
    {
        var mockContext = CreateContext();
        var mockClient = CreateClient(backChannelLogoutUri: null);

        await Notifier.NotifyAsync(
            mockContext.Object,
            mockClient.Object,
            SubjectId,
            SessionId,
            CancellationToken.None
        );

        Assert.Null(CapturedJob);
    }

    [Fact]
    public async Task NotifyAsync_WhenNoSubjectAndNoSession_DoesNothing()
    {
        var mockContext = CreateContext();
        var mockClient = CreateClient(LogoutUri);

        await Notifier.NotifyAsync(
            mockContext.Object,
            mockClient.Object,
            subjectId: null,
            sessionId: null,
            CancellationToken.None
        );

        Assert.Null(CapturedJob);
    }

    [Fact]
    public async Task NotifyAsync_WhenTheTenantDoesNotSupportBackChannelLogout_DoesNothing()
    {
        var mockContext = CreateContext(supported: false);
        var mockClient = CreateStrictMock<OpenIdClient>();
        mockClient
            .SetupGet(x => x.Settings)
            .Returns(CreateStrictMock<IReadOnlySettingCollection>().Object)
            .Verifiable();

        await Notifier.NotifyAsync(
            mockContext.Object,
            mockClient.Object,
            SubjectId,
            SessionId,
            CancellationToken.None
        );

        Assert.Null(CapturedJob);
    }

    [Fact]
    public async Task NotifyAsync_WhenTheTenantDoesNotSupportSessions_OmitsTheSid()
    {
        var mockContext = CreateContext(sessionSupported: false, issuesToken: true);
        var mockClient = CreateClient(LogoutUri);
        SetupClientId(mockClient);
        SetupCredentials(
            mockContext,
            mockClient,
            new ClientJwtCredentials(CreateSigningCredentials(), null)
        );
        MockSubjectIdentifierService
            .Setup(x => x.ProjectSubjectId(mockContext.Object, mockClient.Object, SubjectId))
            .Returns(SubjectId)
            .Verifiable();
        var captured = new JwtIssuanceParameters[1];
        SetupTokenGeneration(captured);
        SetupDispatch();

        await Notifier.NotifyAsync(
            mockContext.Object,
            mockClient.Object,
            SubjectId,
            SessionId,
            CancellationToken.None
        );

        var claims = captured[0].ExtraPayloadClaims;
        Assert.NotNull(claims);
        Assert.Equal(SubjectId, claims[JoseClaimNames.Payload.Sub]);
        Assert.False(claims.ContainsKey(JoseClaimNames.Payload.Sid));
    }

    [Fact]
    public async Task NotifyAsync_WhenThereIsNoSession_DispatchesALogoutTokenWithTheSubjectAlone()
    {
        const string projectedSubject = "pairwise-sub";
        var mockContext = CreateContext(issuesToken: true);
        var mockClient = CreateClient(LogoutUri);
        SetupClientId(mockClient);
        var signingCredentials = CreateSigningCredentials();
        var credentials = new ClientJwtCredentials(signingCredentials, null);
        SetupCredentials(mockContext, mockClient, credentials);
        MockSubjectIdentifierService
            .Setup(x => x.ProjectSubjectId(mockContext.Object, mockClient.Object, SubjectId))
            .Returns(projectedSubject)
            .Verifiable();
        var captured = new JwtIssuanceParameters[1];
        SetupTokenGeneration(captured);
        SetupDispatch();

        await Notifier.NotifyAsync(
            mockContext.Object,
            mockClient.Object,
            SubjectId,
            sessionId: null,
            CancellationToken.None
        );

        Assert.Equal(LogoutToken, CapturedJob?.LogoutToken);
        var claims = captured[0].ExtraPayloadClaims;
        Assert.NotNull(claims);
        Assert.Equal(projectedSubject, claims[JoseClaimNames.Payload.Sub]);
        var hasSessionId = claims.ContainsKey(JoseClaimNames.Payload.Sid);
        Assert.False(hasSessionId);
    }

    [Fact]
    public async Task NotifyAsync_WhenTheSessionIdIsEmpty_DispatchesALogoutTokenWithTheSubjectAlone()
    {
        const string projectedSubject = "pairwise-sub";
        var mockContext = CreateContext(issuesToken: true);
        var mockClient = CreateClient(LogoutUri);
        SetupClientId(mockClient);
        var signingCredentials = CreateSigningCredentials();
        var credentials = new ClientJwtCredentials(signingCredentials, null);
        SetupCredentials(mockContext, mockClient, credentials);
        MockSubjectIdentifierService
            .Setup(x => x.ProjectSubjectId(mockContext.Object, mockClient.Object, SubjectId))
            .Returns(projectedSubject)
            .Verifiable();
        var captured = new JwtIssuanceParameters[1];
        SetupTokenGeneration(captured);
        SetupDispatch();

        await Notifier.NotifyAsync(
            mockContext.Object,
            mockClient.Object,
            SubjectId,
            sessionId: string.Empty,
            CancellationToken.None
        );

        Assert.Equal(LogoutToken, CapturedJob?.LogoutToken);
        var claims = captured[0].ExtraPayloadClaims;
        Assert.NotNull(claims);
        Assert.Equal(projectedSubject, claims[JoseClaimNames.Payload.Sub]);
        var hasSessionId = claims.ContainsKey(JoseClaimNames.Payload.Sid);
        Assert.False(hasSessionId);
    }

    [Fact]
    public async Task NotifyAsync_WhenTheSubjectIdIsEmpty_DispatchesALogoutTokenWithTheSessionAlone()
    {
        var mockContext = CreateContext(issuesToken: true);
        var mockClient = CreateClient(LogoutUri);
        SetupClientId(mockClient);
        var signingCredentials = CreateSigningCredentials();
        var credentials = new ClientJwtCredentials(signingCredentials, null);
        SetupCredentials(mockContext, mockClient, credentials);
        var captured = new JwtIssuanceParameters[1];
        SetupTokenGeneration(captured);
        SetupDispatch();

        await Notifier.NotifyAsync(
            mockContext.Object,
            mockClient.Object,
            subjectId: string.Empty,
            SessionId,
            CancellationToken.None
        );

        Assert.Equal(LogoutToken, CapturedJob?.LogoutToken);
        var claims = captured[0].ExtraPayloadClaims;
        Assert.NotNull(claims);
        Assert.Equal(SessionId, claims[JoseClaimNames.Payload.Sid]);
        var hasSubject = claims.ContainsKey(JoseClaimNames.Payload.Sub);
        Assert.False(hasSubject);
    }

    [Fact]
    public async Task NotifyAsync_WhenClientRegistersIdTokenEncryption_EncryptsLogoutTokenWithIssuerInHeader()
    {
        var mockContext = CreateContext(issuesToken: true);
        var mockClient = CreateClient(LogoutUri);
        SetupClientId(mockClient);
        var encryptionCredentials = new JoseEncryptionCredentials(
            CreateLooseMock<SecretKey>().Object,
            CreateLooseMock<KeyManagementAlgorithm>().Object,
            CreateLooseMock<AuthenticatedEncryptionAlgorithm>().Object
        );
        SetupCredentials(
            mockContext,
            mockClient,
            new ClientJwtCredentials(CreateSigningCredentials(), encryptionCredentials)
        );
        var captured = new JwtIssuanceParameters[1];
        SetupTokenGeneration(captured);
        SetupDispatch();

        await Notifier.NotifyAsync(
            mockContext.Object,
            mockClient.Object,
            subjectId: null,
            SessionId,
            CancellationToken.None
        );

        var parameters = captured[0];
        Assert.Same(encryptionCredentials, parameters.EncryptionCredentials);
        Assert.NotNull(parameters.ExtraEncryptionHeaderClaims);
        Assert.Equal(Issuer, parameters.ExtraEncryptionHeaderClaims[JoseClaimNames.Payload.Iss]);
    }

    [Fact]
    public async Task NotifyAsync_WhenRegistrationCannotBeHonored_LogsWarningAndDoesNothing()
    {
        var mockContext = CreateContext();
        var mockClient = CreateClient(LogoutUri);
        SetupClientId(mockClient);
        var exception = new OpenIdException(CreateLooseMock<IOpenIdError>().Object);
        MockClientJwtCredentialSelector
            .Setup(x =>
                x.SelectCredentialsAsync(
                    mockContext.Object,
                    mockClient.Object,
                    ClientJwtProtectionSettings.IdToken,
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(exception)
            .Verifiable();
        SetupNotProtectedWarning(exception);

        await Notifier.NotifyAsync(
            mockContext.Object,
            mockClient.Object,
            SubjectId,
            SessionId,
            CancellationToken.None
        );

        Assert.Null(CapturedJob);
    }

    [Fact]
    public async Task NotifyAsync_WhenNoSigningCredentials_LogsWarningAndDoesNothing()
    {
        var mockContext = CreateContext();
        var mockClient = CreateClient(LogoutUri);
        SetupClientId(mockClient);
        SetupCredentials(mockContext, mockClient, new ClientJwtCredentials(null, null));
        SetupNotProtectedWarning(exception: null);

        await Notifier.NotifyAsync(
            mockContext.Object,
            mockClient.Object,
            SubjectId,
            SessionId,
            CancellationToken.None
        );

        Assert.Null(CapturedJob);
    }
    #endregion
}
