// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Moq;
using NCode.Buffers;
using NCode.Identity.AspNetCore;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Connections;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Settings;
using NCode.Jose.Json;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Connections;

public class DefaultPresentedTokenValidatorTests : BaseTests
{
    private const string TenantId = "tenant-1";
    private const string TenantIssuer = "https://op.test/acme";
    private const string TokenEndpointUrl = "https://op.test/acme/oauth2/token";
    private const string UpstreamIssuer = "https://idp.test";
    private const string ClientId = "portal-web";
    private const string Token = "header.payload.signature";
    private const string UntypedHeader = """{"alg":"RS256"}""";
    private const string JwtHeader = """{"alg":"RS256","typ":"JWT"}""";
    private const string AccessTokenHeader = """{"alg":"RS256","typ":"at+jwt"}""";
    private const string TenantAudiencePayload = """
        {"iss":"https://idp.test","sub":"user-1","aud":"https://op.test/acme","exp":2000000000,"iat":1700000000}
        """;

    private static PresentedTokenOptions SubjectOnly { get; } =
        Options([PresentedTokenUses.SubjectToken], null);

    private static PresentedTokenOptions AssertionOnly { get; } =
        Options([PresentedTokenUses.Assertion], null);

    private static PresentedTokenOptions BothUses { get; } =
        Options([PresentedTokenUses.SubjectToken, PresentedTokenUses.Assertion], null);

    private Mock<IConnectionResolver> MockConnectionResolver { get; }
    private Mock<IUpstreamPrincipalFactory> MockPrincipalFactory { get; }
    private Mock<IConnectionStrategyCatalog> MockCatalog { get; }
    private Mock<OpenIdContext> MockContext { get; }
    private Mock<OpenIdClient> MockClient { get; }
    private Mock<IReadOnlySettingCollection> MockClientSettings { get; }
    private List<Mock<IPresentedTokenStrategy>> Strategies { get; } = [];
    private List<ResolvedConnection> Allowed { get; } = [];
    private List<ResolvedConnection> EnabledOnly { get; } = [];
    private ClaimsPrincipal Principal { get; } = CreatePrincipal();
    private DefaultPresentedTokenValidator Validator { get; }

    public DefaultPresentedTokenValidatorTests()
    {
        MockConnectionResolver = CreateStrictMock<IConnectionResolver>();
        MockPrincipalFactory = CreateStrictMock<IUpstreamPrincipalFactory>();
        MockCatalog = CreateStrictMock<IConnectionStrategyCatalog>();
        MockContext = CreateStrictMock<OpenIdContext>();
        MockClient = CreateStrictMock<OpenIdClient>();
        MockClientSettings = CreateLooseMock<IReadOnlySettingCollection>();

        MockClient.SetupGet(x => x.ClientId).Returns(ClientId);
        MockClient.SetupGet(x => x.IsConfidential).Returns(true);
        MockClient.SetupGet(x => x.Settings).Returns(MockClientSettings.Object);

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Scheme = "https";
        httpContext.Request.Host = new HostString("attacker.test");
        httpContext.Request.PathBase = "/acme";
        httpContext.Request.Path = "/oauth2/token";
        MockContext.SetupGet(x => x.Http).Returns(httpContext);

        var baseAddressHost = new HostString("op.test");
        var baseAddress = new UriDescriptor
        {
            Scheme = "https",
            Host = baseAddressHost,
            Path = new PathString("/acme"),
        };
        var mockTenant = CreateStrictMock<OpenIdTenant>();
        mockTenant.SetupGet(x => x.Issuer).Returns(TenantIssuer);
        mockTenant.SetupGet(x => x.MtlsEndpointAliasAuthority).Returns((string?)null);
        mockTenant.SetupGet(x => x.BaseAddress).Returns(baseAddress);
        MockContext.SetupGet(x => x.Tenant).Returns(mockTenant.Object);

        MockCatalog
            .SetupGet(x => x.Strategies)
            .Returns(() =>
                Strategies.Select(strategy => (IConnectionStrategy)strategy.Object).ToList()
            );

        MockConnectionResolver
            .Setup(x =>
                x.GetAllowedAsync(
                    MockContext.Object,
                    MockClientSettings.Object,
                    ConnectionSignInMethods.Redirect,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(() => ValueTask.FromResult<IReadOnlyList<ResolvedConnection>>([.. Allowed]));

        MockConnectionResolver
            .Setup(x =>
                x.GetEnabledAsync(
                    MockContext.Object,
                    ConnectionSignInMethods.Redirect,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(() =>
                ValueTask.FromResult<IReadOnlyList<ResolvedConnection>>([
                    .. Allowed,
                    .. EnabledOnly,
                ])
            );

        var mockLogger = CreateLooseMock<ILogger<DefaultPresentedTokenValidator>>();
        Validator = new DefaultPresentedTokenValidator(
            MockConnectionResolver.Object,
            MockPrincipalFactory.Object,
            MockCatalog.Object,
            mockLogger.Object
        );
    }

    private static ClaimsPrincipal CreatePrincipal()
    {
        var identity = new ClaimsIdentity("presented");
        return new ClaimsPrincipal(identity);
    }

    private static PresentedTokenOptions Options(
        string[] uses,
        IReadOnlyDictionary<string, ImmutableArray<string>>? audiences
    ) =>
        new()
        {
            Uses = [.. uses],
            Audiences =
                audiences?.ToFrozenDictionary(StringComparer.Ordinal)
                ?? FrozenDictionary<string, ImmutableArray<string>>.Empty,
        };

    private static PresentedTokenOptions OptionsWithAudience(string audience)
    {
        var audiences = new Dictionary<string, ImmutableArray<string>> { [audience] = [ClientId] };
        return Options([PresentedTokenUses.SubjectToken], audiences);
    }

    private static PresentedTokenValidation Valid(string header, string payload)
    {
        var headerElement = JsonElement.Parse(header);
        var payloadElement = JsonElement.Parse(payload);
        var identity = new UpstreamIdentity
        {
            Subject = "user-1",
            Issuer = UpstreamIssuer,
            Claims = [],
            ClaimMapping = new ConnectionClaimMapping(),
            DefaultClaims = new Dictionary<string, ImmutableArray<string>>(),
        };
        return PresentedTokenValidation.Success(identity, headerElement, payloadElement);
    }

    private static string CompactTokenOf(string payload)
    {
        var bytes = SecureEncoding.UTF8.GetBytes(payload);
        var segment = BinaryTextEncoding.EncodeToString(bytes, BinaryTextFormat.Base64UrlStrict);
        return $"e30.{segment}.c2ln";
    }

    private ResolvedConnection AddConnection(
        string name,
        PresentedTokenOptions options,
        PresentedTokenValidation? validation = null,
        bool readsIssuer = true,
        bool namesIssuer = true,
        bool mfaRequired = false,
        bool emailMfaRequired = false
    )
    {
        var mockStrategy = CreateStrictMock<IPresentedTokenStrategy>();
        mockStrategy.SetupGet(x => x.SignInMethod).Returns(ConnectionSignInMethods.Redirect);

        string? readIssuer = readsIssuer ? UpstreamIssuer : null;
        mockStrategy
            .Setup(x => x.TryReadIssuer(It.IsAny<string>(), out readIssuer))
            .Returns(readsIssuer);
        mockStrategy
            .Setup(x => x.NamesIssuer(It.IsAny<JsonElement>(), UpstreamIssuer))
            .Returns(namesIssuer);
        mockStrategy
            .Setup(x => x.GetPresentedTokenOptions(It.IsAny<JsonElement>()))
            .Returns(options);

        if (validation is not null)
        {
            mockStrategy
                .Setup(x =>
                    x.ValidateAsync(
                        MockContext.Object,
                        It.IsAny<ResolvedConnection>(),
                        It.IsAny<string>(),
                        It.IsAny<TimeSpan>(),
                        It.IsAny<CancellationToken>()
                    )
                )
                .ReturnsAsync(validation);
        }

        var mockSettings = CreateLooseMock<IReadOnlySettingCollection>();
        mockSettings.Setup(x => x.GetValue(OpenIdSettingKeys.MfaRequired)).Returns(mfaRequired);
        mockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.EmailMfaRequired))
            .Returns(emailMfaRequired);

        var projection = new PersistedConnectionBuilder
        {
            TenantId = TenantId,
            ConnectionId = $"id-{name}",
            Name = name,
            DisplayName = name,
            Options = JsonElements.EmptyObject,
        }.BuildSignInProjection();

        var connection = new ResolvedConnection
        {
            Connection = projection,
            Strategy = mockStrategy.Object,
            Settings = mockSettings.Object,
        };

        Strategies.Add(mockStrategy);
        Allowed.Add(connection);
        return connection;
    }

    private ValueTask<PresentedTokenValidationResult> ValidateAsync(
        string use = PresentedTokenUses.SubjectToken,
        string tokenTypeIdentifier = OpenIdProtocol.TokenTypeIdentifiers.IdToken,
        string? connectionName = null,
        string token = Token,
        CancellationToken cancellationToken = default
    ) =>
        Validator.ValidateAsync(
            MockContext.Object,
            MockClient.Object,
            token,
            tokenTypeIdentifier,
            use,
            connectionName,
            cancellationToken
        );

    private void SetupPrincipal() =>
        MockPrincipalFactory
            .Setup(x =>
                x.CreateAsync(
                    MockContext.Object,
                    It.IsAny<ResolvedConnection>(),
                    It.IsAny<UpstreamIdentity>(),
                    "presented",
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(Principal);

    #region ValidateAsync Tests

    [Fact]
    public async Task ValidateAsync_WhenNoStrategyReadsTheIssuer_RefusesAsUnreadable()
    {
        AddConnection("corp", SubjectOnly, readsIssuer: false);

        var result = await ValidateAsync();

        Assert.False(result.IsValid);
        Assert.Equal("unreadable", result.FailureReason);
        Assert.Null(result.Connection);
    }

    [Fact]
    public async Task ValidateAsync_WhenNoConnectionNamesTheIssuer_CallsNoStrategyValidation()
    {
        // The strategy mock is strict and sets up no validation, so any outbound verification fails the test.
        AddConnection("corp", SubjectOnly, namesIssuer: false);

        var result = await ValidateAsync();

        Assert.False(result.IsValid);
        Assert.Equal("unknown_issuer", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheConnectionDoesNotListTheUse_RefusesAsUnknownIssuer()
    {
        AddConnection("corp", AssertionOnly);

        var result = await ValidateAsync();

        Assert.False(result.IsValid);
        Assert.Equal("unknown_issuer", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheConnectionListsNoUse_RefusesAsUnknownIssuer()
    {
        AddConnection("corp", PresentedTokenOptions.Empty);

        var result = await ValidateAsync();

        Assert.False(result.IsValid);
        Assert.Equal("unknown_issuer", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheConnectionRequiresAnMfa_RefusesAsUnknownIssuer()
    {
        AddConnection("corp", SubjectOnly, mfaRequired: true);

        var result = await ValidateAsync();

        Assert.False(result.IsValid);
        Assert.Equal("unknown_issuer", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheConnectionRequiresAnEmailMfa_RefusesAsUnknownIssuer()
    {
        AddConnection("corp", SubjectOnly, emailMfaRequired: true);

        var result = await ValidateAsync();

        Assert.False(result.IsValid);
        Assert.Equal("unknown_issuer", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheRequestNamesAnotherConnection_RefusesAsUnknownIssuer()
    {
        AddConnection("corp", SubjectOnly);

        var result = await ValidateAsync(connectionName: "other");

        Assert.False(result.IsValid);
        Assert.Equal("unknown_issuer", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheRequestNamesOneOfTwoConnections_SelectsIt()
    {
        var validation = Valid(JwtHeader, TenantAudiencePayload);
        AddConnection("first", SubjectOnly);
        var second = AddConnection("second", SubjectOnly, validation);
        SetupPrincipal();

        var result = await ValidateAsync(connectionName: "SECOND");

        Assert.True(result.IsValid);
        Assert.Same(second, result.Connection);
    }

    [Fact]
    public async Task ValidateAsync_WhenTwoConnectionsAreEntitledForASubjectToken_RefusesAsAmbiguousIssuer()
    {
        AddConnection("first", SubjectOnly);
        AddConnection("second", SubjectOnly);
        var token = CompactTokenOf(TenantAudiencePayload);

        var result = await ValidateAsync(token: token);

        Assert.False(result.IsValid);
        Assert.Equal("ambiguous_issuer", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenTwoConnectionsAcceptAnAssertion_RefusesAsAmbiguousIssuer()
    {
        AddConnection("first", AssertionOnly);
        AddConnection("second", AssertionOnly);

        var result = await ValidateAsync(use: PresentedTokenUses.Assertion);

        Assert.False(result.IsValid);
        Assert.Equal("ambiguous_issuer", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenOnlyOneOfTwoConnectionsListsTheClientForTheAudience_SelectsIt()
    {
        const string payload = """
            {"iss":"https://idp.test","sub":"user-1","aud":"api://portal","exp":2000000000,"iat":1700000000}
            """;
        var listed = OptionsWithAudience("api://portal");
        var validation = Valid(JwtHeader, payload);
        AddConnection("other", SubjectOnly);
        var portal = AddConnection("portal", listed, validation);
        SetupPrincipal();
        var token = CompactTokenOf(payload);

        var result = await ValidateAsync(token: token);

        Assert.True(result.IsValid);
        Assert.Same(portal, result.Connection);
    }

    [Fact]
    public async Task ValidateAsync_WhenNoneOfSeveralConnectionsListsTheClientForTheAudience_RefusesAsUnknownIssuer()
    {
        const string payload = """
            {"iss":"https://idp.test","sub":"user-1","aud":"api://portal","exp":2000000000,"iat":1700000000}
            """;
        AddConnection("first", SubjectOnly);
        AddConnection("second", SubjectOnly);
        var token = CompactTokenOf(payload);

        var result = await ValidateAsync(token: token);

        Assert.False(result.IsValid);
        Assert.Equal("unknown_issuer", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheStrategyRefusesTheToken_RefusesWithItsReason()
    {
        var validation = PresentedTokenValidation.Fail("signature");
        var connection = AddConnection("corp", SubjectOnly, validation);

        var result = await ValidateAsync();

        Assert.False(result.IsValid);
        Assert.Equal("signature", result.FailureReason);
        Assert.Same(connection, result.Connection);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheUseIsNotKnown_RefusesAsUnsupportedUse()
    {
        var validation = Valid(JwtHeader, TenantAudiencePayload);
        var options = Options(["other_use"], null);
        AddConnection("corp", options, validation);

        var result = await ValidateAsync(use: "other_use");

        Assert.False(result.IsValid);
        Assert.Equal("unsupported_use", result.FailureReason);
    }

    #endregion

    #region ValidateAsync Subject Token Tests

    [Fact]
    public async Task ValidateAsync_WhenTheSubjectTokenFitsEveryRule_ReturnsThePrincipalOfTheSelectedConnection()
    {
        var validation = Valid(JwtHeader, TenantAudiencePayload);
        var connection = AddConnection("corp", SubjectOnly, validation);
        SetupPrincipal();

        var result = await ValidateAsync();

        Assert.True(result.IsValid);
        Assert.Same(connection, result.Connection);
        Assert.Same(Principal, result.Principal);
        var expectedPayload = validation.Payload.GetRawText();
        var actualPayload = result.Payload.GetRawText();
        Assert.Equal(expectedPayload, actualPayload);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheStrategyValidates_PassesTheClientsClockSkew()
    {
        var validation = Valid(JwtHeader, TenantAudiencePayload);
        var connection = AddConnection("corp", SubjectOnly, validation);
        SetupPrincipal();
        MockClientSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.ClockSkew))
            .Returns(TimeSpan.FromSeconds(42));

        await ValidateAsync();

        Strategies[0]
            .Verify(
                x =>
                    x.ValidateAsync(
                        MockContext.Object,
                        connection,
                        Token,
                        TimeSpan.FromSeconds(42),
                        It.IsAny<CancellationToken>()
                    ),
                Times.Once
            );
    }

    [Fact]
    public async Task ValidateAsync_WhenTheAudienceIsAnEntryThatListsTheClient_ReturnsThePrincipal()
    {
        const string payload = """
            {"iss":"https://idp.test","sub":"user-1","aud":["api://other","api://portal"],"exp":2000000000,"iat":1700000000}
            """;
        var options = OptionsWithAudience("api://portal");
        var validation = Valid(JwtHeader, payload);
        AddConnection("corp", options, validation);
        SetupPrincipal();

        var result = await ValidateAsync();

        Assert.True(result.IsValid);
    }

    [Fact]
    public async Task ValidateAsync_WhenAnAccessTokenIsTypedAtJwtWithAnApplicationPrefix_ReturnsThePrincipal()
    {
        const string header = """{"alg":"RS256","typ":"application/at+jwt"}""";
        var validation = Valid(header, TenantAudiencePayload);
        AddConnection("corp", SubjectOnly, validation);
        SetupPrincipal();

        var result = await ValidateAsync(
            tokenTypeIdentifier: OpenIdProtocol.TokenTypeIdentifiers.AccessToken
        );

        Assert.True(result.IsValid);
    }

    [Fact]
    public async Task ValidateAsync_WhenAnIdTokenIsTypedAtJwt_RefusesAsInvalidType()
    {
        var validation = Valid(AccessTokenHeader, TenantAudiencePayload);
        AddConnection("corp", SubjectOnly, validation);

        var result = await ValidateAsync();

        Assert.False(result.IsValid);
        Assert.Equal("invalid_type", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenAnAccessTokenIsUntyped_RefusesAsInvalidType()
    {
        var validation = Valid(UntypedHeader, TenantAudiencePayload);
        AddConnection("corp", SubjectOnly, validation);

        var result = await ValidateAsync(
            tokenTypeIdentifier: OpenIdProtocol.TokenTypeIdentifiers.AccessToken
        );

        Assert.False(result.IsValid);
        Assert.Equal("invalid_type", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenAJwtIsTypedAnythingElse_RefusesAsInvalidType()
    {
        const string header = """{"alg":"RS256","typ":"logout+jwt"}""";
        var validation = Valid(header, TenantAudiencePayload);
        AddConnection("corp", SubjectOnly, validation);

        var result = await ValidateAsync(
            tokenTypeIdentifier: OpenIdProtocol.TokenTypeIdentifiers.Jwt
        );

        Assert.False(result.IsValid);
        Assert.Equal("invalid_type", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheSubjectTokenLacksExp_RefusesAsMissingClaim()
    {
        const string payload = """
            {"iss":"https://idp.test","sub":"user-1","aud":"https://op.test/acme","iat":1700000000}
            """;
        var validation = Valid(JwtHeader, payload);
        AddConnection("corp", SubjectOnly, validation);

        var result = await ValidateAsync();

        Assert.False(result.IsValid);
        Assert.Equal("missing_claim", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheSubjectTokenIsBoundToAKey_RefusesAsBoundToken()
    {
        const string payload = """
            {"iss":"https://idp.test","sub":"user-1","aud":"https://op.test/acme","exp":2000000000,"iat":1700000000,"cnf":{"jkt":"x"}}
            """;
        var validation = Valid(JwtHeader, payload);
        AddConnection("corp", SubjectOnly, validation);

        var result = await ValidateAsync();

        Assert.False(result.IsValid);
        Assert.Equal("bound_token", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheTokenIsAnAssertionThatAConnectionAccepts_RefusesAsAssertion()
    {
        var validation = Valid(JwtHeader, TenantAudiencePayload);
        AddConnection("corp", BothUses, validation);

        var result = await ValidateAsync();

        Assert.False(result.IsValid);
        Assert.Equal("assertion", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenAnAssertionConnectionIsNotInTheClientsAllowedList_RefusesTheAssertionAsSubjectToken()
    {
        var validation = Valid(JwtHeader, TenantAudiencePayload);
        AddConnection("corp", SubjectOnly, validation);
        var partner = AddConnection("partner", BothUses);
        Allowed.Remove(partner);
        EnabledOnly.Add(partner);

        var result = await ValidateAsync();

        Assert.False(result.IsValid);
        Assert.Equal("assertion", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheSubjectIsTheClientIdOfTheToken_RefusesAsClientToken()
    {
        const string payload = """
            {"iss":"https://idp.test","sub":"app-1","client_id":"app-1","aud":"https://op.test/acme","exp":2000000000,"iat":1700000000}
            """;
        var validation = Valid(AccessTokenHeader, payload);
        AddConnection("corp", SubjectOnly, validation);

        var result = await ValidateAsync(
            tokenTypeIdentifier: OpenIdProtocol.TokenTypeIdentifiers.AccessToken
        );

        Assert.False(result.IsValid);
        Assert.Equal("client_token", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheSubjectIsTheAuthorizedPartyOfTheToken_RefusesAsClientToken()
    {
        const string payload = """
            {"iss":"https://idp.test","sub":"app-1","azp":"app-1","aud":"https://op.test/acme","exp":2000000000,"iat":1700000000}
            """;
        var validation = Valid(JwtHeader, payload);
        AddConnection("corp", SubjectOnly, validation);

        var result = await ValidateAsync();

        Assert.False(result.IsValid);
        Assert.Equal("client_token", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenNoAudienceEntitlesTheClient_RefusesAsAudience()
    {
        const string payload = """
            {"iss":"https://idp.test","sub":"user-1","aud":"api://unlisted","exp":2000000000,"iat":1700000000}
            """;
        var validation = Valid(JwtHeader, payload);
        AddConnection("corp", SubjectOnly, validation);

        var result = await ValidateAsync();

        Assert.False(result.IsValid);
        Assert.Equal("audience", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheClientIsPublic_RefusesAsAudience()
    {
        MockClient.SetupGet(x => x.IsConfidential).Returns(false);
        var validation = Valid(JwtHeader, TenantAudiencePayload);
        AddConnection("corp", SubjectOnly, validation);

        var result = await ValidateAsync();

        Assert.False(result.IsValid);
        Assert.Equal("audience", result.FailureReason);
    }

    #endregion

    #region ValidateAsync Assertion Tests

    [Fact]
    public async Task ValidateAsync_WhenTheAssertionNamesTheTokenEndpoint_ReturnsThePrincipal()
    {
        var payload = $$"""
            {"iss":"https://idp.test","sub":"user-1","aud":["{{TokenEndpointUrl}}","{{TenantIssuer}}"],"client_id":"{{ClientId}}","exp":2000000000,"iat":1700000000,"jti":"j-1"}
            """;
        var validation = Valid(JwtHeader, payload);
        var connection = AddConnection("corp", AssertionOnly, validation);
        SetupPrincipal();

        var result = await ValidateAsync(use: PresentedTokenUses.Assertion);

        Assert.True(result.IsValid);
        Assert.Same(connection, result.Connection);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheAssertionIsTypedAtJwt_RefusesAsInvalidType()
    {
        const string payload = """
            {"aud":"https://op.test/acme","exp":2000000000,"iat":1700000000,"jti":"j-1"}
            """;
        var validation = Valid(AccessTokenHeader, payload);
        AddConnection("corp", AssertionOnly, validation);

        var result = await ValidateAsync(use: PresentedTokenUses.Assertion);

        Assert.False(result.IsValid);
        Assert.Equal("invalid_type", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheAssertionIsAlsoAddressedToAnotherServer_RefusesAsAudience()
    {
        const string payload = """
            {"aud":["https://op.test/acme","https://other.test"],"exp":2000000000,"iat":1700000000,"jti":"j-1"}
            """;
        var validation = Valid(JwtHeader, payload);
        AddConnection("corp", AssertionOnly, validation);

        var result = await ValidateAsync(use: PresentedTokenUses.Assertion);

        Assert.False(result.IsValid);
        Assert.Equal("audience", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheAssertionNamesAnotherClient_RefusesAsClientMismatch()
    {
        const string payload = """
            {"aud":"https://op.test/acme","client_id":"other","exp":2000000000,"iat":1700000000,"jti":"j-1"}
            """;
        var validation = Valid(JwtHeader, payload);
        AddConnection("corp", AssertionOnly, validation);

        var result = await ValidateAsync(use: PresentedTokenUses.Assertion);

        Assert.False(result.IsValid);
        Assert.Equal("client_mismatch", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheAssertionIsBoundToAKey_RefusesAsBoundToken()
    {
        const string payload = """
            {"aud":"https://op.test/acme","cnf":{"jkt":"x"},"exp":2000000000,"iat":1700000000,"jti":"j-1"}
            """;
        var validation = Valid(JwtHeader, payload);
        AddConnection("corp", AssertionOnly, validation);

        var result = await ValidateAsync(use: PresentedTokenUses.Assertion);

        Assert.False(result.IsValid);
        Assert.Equal("bound_token", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheAssertionLacksJti_RefusesAsMissingClaim()
    {
        const string payload = """
            {"aud":"https://op.test/acme","exp":2000000000,"iat":1700000000}
            """;
        var validation = Valid(JwtHeader, payload);
        AddConnection("corp", AssertionOnly, validation);

        var result = await ValidateAsync(use: PresentedTokenUses.Assertion);

        Assert.False(result.IsValid);
        Assert.Equal("missing_claim", result.FailureReason);
    }

    #endregion
}
