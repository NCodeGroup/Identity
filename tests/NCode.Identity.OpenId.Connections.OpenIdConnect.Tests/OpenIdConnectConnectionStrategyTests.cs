// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Buffers;
using NCode.Identity.OpenId.Client;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.Settings;
using NCode.Jose.Algorithms;
using NCode.Jwt.Validation;
using NCode.Secrets;
using NCode.Secrets.KeyMaterial;
using NCode.Secrets.Keys;
using Xunit;

namespace NCode.Identity.OpenId.Connections.OpenIdConnect.Tests;

public class OpenIdConnectConnectionStrategyTests : BaseTests, IAsyncLifetime
{
    private static JsonElement Json(string json) => JsonSerializer.Deserialize<JsonElement>(json);

    private const string Issuer = "https://idp.example";

    private FakeTimeProvider TimeProvider { get; } = new(DateTimeOffset.UnixEpoch);

    private Mock<OpenIdConnectProvider> CreateProviderMock()
    {
        var metadataResolver = CreateStrictMock<IProviderMetadataResolver>();
        var keySetResolver = CreateStrictMock<IProviderKeySetResolver>();
        var credentialProvider = CreateStrictMock<IConnectionCredentialProvider>();
        return CreateStrictMock<OpenIdConnectProvider>(
            metadataResolver.Object,
            keySetResolver.Object,
            credentialProvider.Object,
            NullLogger<OpenIdConnectProvider>.Instance
        );
    }

    private OpenIdConnectConnectionStrategy CreateStrategy(
        IConnectionClaimMappingValidator? validator = null,
        OpenIdConnectProvider? provider = null,
        ITokenClient? tokenClient = null,
        IIdTokenValidator? idTokenValidator = null,
        IAlgorithmCollectionProvider? algorithmCollectionProvider = null,
        IJwtValidator? jwtValidator = null
    )
    {
        var claimMappingValidator =
            validator ?? CreateStrictMock<IConnectionClaimMappingValidator>().Object;
        var connectionProvider = provider ?? CreateProviderMock().Object;
        var tokens = tokenClient ?? CreateStrictMock<ITokenClient>().Object;
        var idTokens = idTokenValidator ?? CreateStrictMock<IIdTokenValidator>().Object;
        var algorithms =
            algorithmCollectionProvider ?? CreateStrictMock<IAlgorithmCollectionProvider>().Object;
        var jwts = jwtValidator ?? CreateStrictMock<IJwtValidator>().Object;
        return new OpenIdConnectConnectionStrategy(
            claimMappingValidator,
            connectionProvider,
            tokens,
            idTokens,
            algorithms,
            jwts,
            TimeProvider
        );
    }

    private string? Validate(string optionsJson)
    {
        var settings = CreateStrictMock<IReadOnlySettingCollection>();
        return CreateStrategy().ValidateOptions(Json(optionsJson), settings.Object);
    }

    private ResolvedConnection CreateConnection(string optionsJson) =>
        new()
        {
            Connection = new ConnectionSignInProjection
            {
                TenantId = "acme",
                ConnectionId = "connection-1",
                Name = "corp",
                Strategy = "oidc",
                DisplayName = "Corp",
                IsEnabled = true,
                Options = Json(optionsJson),
                Settings = Json("{}"),
            },
            Strategy = CreateStrictMock<IConnectionStrategy>().Object,
            Settings = CreateStrictMock<IReadOnlySettingCollection>().Object,
        };

    private RedirectSignInBeginContext CreateBeginContext(
        bool forceAuthentication = false,
        TimeSpan? maxAge = null
    ) =>
        new()
        {
            OpenIdContext = CreateStrictMock<OpenIdContext>().Object,
            Connection = CreateConnection(Options("")),
            CallbackUri = "https://acme.auth.test/account/connections/corp/callback",
            State = "state-1",
            ForceAuthentication = forceAuthentication,
            MaxAge = maxAge,
        };

    private static OpenIdProviderMetadata CreateMetadata(
        string authorizationEndpoint = $"{Issuer}/authorize",
        List<string>? codeChallengeMethods = null
    ) =>
        new()
        {
            Issuer = Issuer,
            AuthorizationEndpoint = authorizationEndpoint,
            CodeChallengeMethodsSupported = codeChallengeMethods,
        };

    private async ValueTask<RedirectSignInStart> StartAsync(
        RedirectSignInBeginContext context,
        OpenIdProviderMetadata? metadata,
        CancellationToken cancellationToken
    )
    {
        var provider = CreateProviderMock();
        provider
            .Setup(x =>
                x.GetMetadataOrDefaultAsync(
                    context.Connection,
                    It.IsAny<OpenIdConnectConnectionOptions>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(metadata)
            .Verifiable();

        return await CreateStrategy(provider: provider.Object)
            .BeginAsync(context, cancellationToken);
    }

    private static Dictionary<string, string> ParseQuery(string uri)
    {
        var query = uri[(uri.IndexOf('?') + 1)..];
        return query
            .Split('&')
            .Select(pair => pair.Split('=', 2))
            .ToDictionary(parts => parts[0], parts => Uri.UnescapeDataString(parts[1]));
    }

    private static string Options(string members) =>
        $$"""{"issuer":"https://idp.example","client_id":"c1","client_authentication_method":"client_secret_basic"{{members}}}""";

    #region ValidateOptions Tests

    [Theory]
    [InlineData("")]
    [InlineData(""","scopes":["openid","profile"]""")]
    [InlineData(""","scopes":["profile","email","profile"]""")]
    public void ValidateOptions_WhenOptionsAreValid_IsAccepted(string members)
    {
        Assert.Null(Validate(Options(members)));
    }

    [Theory]
    [InlineData(
        """{"client_id":"c1","client_authentication_method":"client_secret_basic"}""",
        "issuer: "
    )]
    [InlineData(
        """{"issuer":"http://idp.example","client_id":"c1","client_authentication_method":"client_secret_basic"}""",
        "issuer: "
    )]
    [InlineData(
        """{"issuer":"https://idp.example/?a=b","client_id":"c1","client_authentication_method":"client_secret_basic"}""",
        "issuer: "
    )]
    [InlineData(
        """{"issuer":"https://idp.example/#a","client_id":"c1","client_authentication_method":"client_secret_basic"}""",
        "issuer: "
    )]
    [InlineData(
        """{"issuer":"https://idp.example","client_authentication_method":"client_secret_basic"}""",
        "client_id: "
    )]
    [InlineData(
        """{"issuer":"https://idp.example","client_id":"c1","client_authentication_method":"none"}""",
        "client_authentication_method: "
    )]
    [InlineData(
        """{"issuer":"https://idp.example","client_id":"c1"}""",
        "client_authentication_method: "
    )]
    [InlineData(
        """{"issuer":"https://idp.example","client_id":"c1","client_authentication_method":"client_secret_basic","client_secret":"x"}""",
        "client_secret: "
    )]
    [InlineData(
        """{"issuer":"https://idp.example","client_id":"c1","client_authentication_method":"client_secret_basic","scopes":["a b"]}""",
        "scopes: "
    )]
    [InlineData(
        """{"issuer":"https://idp.example","client_id":"c1","client_authentication_method":"client_secret_basic","scopes":"openid"}""",
        "scopes: "
    )]
    [InlineData(
        """{"issuer":"https://@idp.example","client_id":"c1","client_authentication_method":"client_secret_basic"}""",
        "issuer: "
    )]
    [InlineData(
        """{"issuer":" https://idp.example","client_id":"c1","client_authentication_method":"client_secret_basic"}""",
        "issuer: "
    )]
    [InlineData(
        """{"issuer":"https://idp.example ","client_id":"c1","client_authentication_method":"client_secret_basic"}""",
        "issuer: "
    )]
    [InlineData(
        """{"issuer":"https://idp.example?","client_id":"c1","client_authentication_method":"client_secret_basic"}""",
        "issuer: "
    )]
    [InlineData("[]", "issuer: ")]
    public void ValidateOptions_WhenOptionsAreInvalid_IsRefusedWithTheMember(
        string optionsJson,
        string prefix
    )
    {
        var error = Validate(optionsJson);

        Assert.NotNull(error);
        Assert.StartsWith(prefix, error, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateOptions_WhenTheIssuerIsTooLong_IsRefusedWithTheMember()
    {
        var longIssuer = "https://idp.example/" + new string('a', 1000);
        var optionsJson =
            $$"""{"issuer":"{{longIssuer}}","client_id":"c1","client_authentication_method":"client_secret_basic"}""";

        var error = Validate(optionsJson);

        Assert.NotNull(error);
        Assert.StartsWith("issuer: ", error, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateOptions_WhenPresentedTokensAreValid_ReturnsNull()
    {
        var members = ""","presented_tokens":{"uses":["subject_token"]}""";

        var error = Validate(Options(members));

        Assert.Null(error);
    }

    [Fact]
    public void ValidateOptions_WhenPresentedTokensAreInvalid_ReturnsItsError()
    {
        var members = ""","presented_tokens":{"uses":[]}""";

        var error = Validate(Options(members));

        Assert.NotNull(error);
        Assert.StartsWith("presented_tokens: ", error, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateOptions_WhenTheMappingIsInvalid_IsRefused()
    {
        var validator = CreateStrictMock<IConnectionClaimMappingValidator>();
        var settings = CreateStrictMock<IReadOnlySettingCollection>();
        validator
            .Setup(x => x.Validate(It.IsAny<JsonElement>(), settings.Object))
            .Returns("claim_mapping: invalid.")
            .Verifiable();
        var strategy = CreateStrategy(validator.Object);

        var error = strategy.ValidateOptions(
            Json(Options(""","claim_mapping":{"claims":{}}""")),
            settings.Object
        );

        Assert.Equal("claim_mapping: invalid.", error);
    }

    #endregion

    #region BeginAsync Tests

    [Fact]
    public async Task BeginAsync_WhenCalled_RedirectsWithCodeAndS256Challenge()
    {
        var context = CreateBeginContext();

        var metadata = CreateMetadata();
        var start = await StartAsync(context, metadata, CancellationToken.None);

        Assert.StartsWith($"{Issuer}/authorize?", start.RedirectUri, StringComparison.Ordinal);
        var query = ParseQuery(start.RedirectUri);
        Assert.Equal("code", query["response_type"]);
        Assert.Equal("c1", query["client_id"]);
        Assert.Equal(context.CallbackUri, query["redirect_uri"]);
        Assert.Equal("openid profile email", query["scope"]);
        Assert.Equal("state-1", query["state"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.False(query.ContainsKey("prompt"));
        Assert.False(query.ContainsKey("max_age"));

        var kept = start.KeptState.GetProperty("code_verifier").GetString();
        Assert.NotNull(kept);
        var keptBytes = SecureEncoding.ASCII.GetBytes(kept);
        var digest = SHA256.HashData(keptBytes);
        var challenge = BinaryTextEncoding.EncodeToString(digest, BinaryTextFormat.Base64UrlStrict);
        Assert.Equal(challenge, query["code_challenge"]);
    }

    [Fact]
    public async Task BeginAsync_WhenTheEndpointHasAQuery_AppendsWithAmpersand()
    {
        var context = CreateBeginContext();

        var metadata = CreateMetadata($"{Issuer}/authorize?tenant=1");
        var start = await StartAsync(context, metadata, CancellationToken.None);

        Assert.StartsWith(
            $"{Issuer}/authorize?tenant=1&response_type=code&",
            start.RedirectUri,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task BeginAsync_WhenForceAuthentication_AsksForPromptLogin()
    {
        var context = CreateBeginContext(forceAuthentication: true);

        var metadata = CreateMetadata();
        var start = await StartAsync(context, metadata, CancellationToken.None);

        Assert.Equal("login", ParseQuery(start.RedirectUri)["prompt"]);
    }

    [Fact]
    public async Task BeginAsync_WhenMaxAgeIsSet_SendsMaxAge()
    {
        var context = CreateBeginContext(maxAge: TimeSpan.FromSeconds(300));

        var metadata = CreateMetadata();
        var start = await StartAsync(context, metadata, CancellationToken.None);

        Assert.Equal("300", ParseQuery(start.RedirectUri)["max_age"]);
        Assert.Equal(300, start.KeptState.GetProperty("max_age_seconds").GetInt64());
    }

    [Fact]
    public async Task BeginAsync_WhenCalled_KeepsTheNonceAndVerifier()
    {
        var context = CreateBeginContext();

        var metadata = CreateMetadata();
        var start = await StartAsync(context, metadata, CancellationToken.None);

        var query = ParseQuery(start.RedirectUri);
        var kept = start.KeptState;
        Assert.Equal(query["nonce"], kept.GetProperty("nonce").GetString());
        Assert.Equal(43, kept.GetProperty("code_verifier").GetString()?.Length);
        Assert.Equal(JsonValueKind.Null, kept.GetProperty("max_age_seconds").ValueKind);
    }

    [Fact]
    public async Task BeginAsync_WhenTheMetadataIsMissing_Throws()
    {
        var context = CreateBeginContext();

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await StartAsync(context, null, CancellationToken.None)
        );
    }

    [Fact]
    public async Task BeginAsync_WhenTheProviderAdvertisesNoS256_Throws()
    {
        var context = CreateBeginContext();

        var metadata = CreateMetadata(codeChallengeMethods: ["plain"]);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await StartAsync(context, metadata, CancellationToken.None)
        );
    }

    [Fact]
    public async Task BeginAsync_WhenTheProviderAdvertisesS256_RedirectsWithTheChallenge()
    {
        var context = CreateBeginContext();

        var metadata = CreateMetadata(codeChallengeMethods: ["plain", "S256"]);
        var start = await StartAsync(context, metadata, CancellationToken.None);

        Assert.Equal("S256", ParseQuery(start.RedirectUri)["code_challenge_method"]);
    }

    #endregion

    #region CompleteAsync Tests

    private ServiceProvider KeyServices { get; } = CreateKeyServices();

    private static ServiceProvider CreateKeyServices()
    {
        var services = new ServiceCollection();
        services.AddSecretsLibrary();
        return services.BuildServiceProvider();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await KeyServices.DisposeAsync();

    private sealed class CompleteScenario
    {
        public required Mock<OpenIdConnectProvider> Provider { get; init; }

        public required Mock<ITokenClient> Tokens { get; init; }

        public required Mock<IIdTokenValidator> Validator { get; init; }

        public required OpenIdConnectConnectionStrategy Strategy { get; init; }

        public required RedirectSignInCompleteContext Context { get; init; }

        public required ClientRegistration Registration { get; init; }
    }

    private CompleteScenario CreateScenario(
        Dictionary<string, string> parameters,
        string keptState = """{"nonce":"n1","code_verifier":"v1","max_age_seconds":null}"""
    )
    {
        var provider = CreateProviderMock();
        var tokens = CreateStrictMock<ITokenClient>();
        var validator = CreateStrictMock<IIdTokenValidator>();
        var strategy = CreateStrategy(
            provider: provider.Object,
            tokenClient: tokens.Object,
            idTokenValidator: validator.Object
        );
        var context = new RedirectSignInCompleteContext
        {
            OpenIdContext = CreateStrictMock<OpenIdContext>().Object,
            Connection = CreateConnection(Options("")),
            CallbackUri = "https://acme.auth.test/account/connections/corp/callback",
            KeptState = Json(keptState),
            Parameters = parameters.ToFrozenDictionary(StringComparer.Ordinal),
        };
        var registration = new ClientRegistration(Issuer, "c1", "client_secret_basic");
        return new CompleteScenario
        {
            Provider = provider,
            Tokens = tokens,
            Validator = validator,
            Strategy = strategy,
            Context = context,
            Registration = registration,
        };
    }

    private static void SetupMetadata(CompleteScenario scenario, OpenIdProviderMetadata? metadata)
    {
        var connection = scenario.Context.Connection;
        scenario
            .Provider.Setup(x =>
                x.GetMetadataOrDefaultAsync(
                    connection,
                    It.IsAny<OpenIdConnectConnectionOptions>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(metadata)
            .Verifiable();
    }

    private void SetupCredentials(CompleteScenario scenario, bool hasKey)
    {
        var connection = scenario.Context.Connection;
        var keys = new List<SecretKey>();
        if (hasKey)
        {
            var factory = KeyServices.GetRequiredService<ISecretKeyFactory>();
            var metadata = new KeyMetadata { KeyId = "s1" };
            var key = factory.CreateSymmetric(metadata, new byte[32]);
            keys.Add(key);
        }

        var credentials = new ConnectionCredentials(keys);
        scenario
            .Provider.Setup(x => x.GetCredentialsAsync(connection, It.IsAny<CancellationToken>()))
            .ReturnsAsync(credentials)
            .Verifiable();
    }

    private static void SetupRegistration(CompleteScenario scenario)
    {
        var registration = scenario.Registration;
        scenario
            .Provider.Setup(x =>
                x.CreateRegistration(
                    It.IsAny<OpenIdConnectConnectionOptions>(),
                    It.IsAny<IReadOnlyList<SecretKey>?>()
                )
            )
            .Returns(registration)
            .Verifiable();
    }

    private static void SetupToken(CompleteScenario scenario, TokenResult result)
    {
        var registration = scenario.Registration;
        scenario
            .Tokens.Setup(x =>
                x.RequestTokenAsync(
                    registration,
                    It.IsAny<AuthorizationCodeTokenRequest>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(result)
            .Verifiable();
    }

    private static void SetupValidation(CompleteScenario scenario, IdTokenValidationResult result)
    {
        var registration = scenario.Registration;
        scenario
            .Validator.Setup(x =>
                x.ValidateAsync(
                    registration,
                    It.Is<IdTokenValidationRequest>(request =>
                        request.IdToken == "idt" && request.Nonce == "n1"
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(result)
            .Verifiable();
    }

    private static TokenResult CreateTokenResult() =>
        new(new TokenResponse { IdToken = "idt", AccessToken = "at" });

    private static Dictionary<string, string> CodeParameters() =>
        new()
        {
            ["code"] = "code-1",
            ["state"] = "state-1",
            ["iss"] = Issuer,
        };

    private static async ValueTask<string?> FailureAsync(
        CompleteScenario scenario,
        CancellationToken cancellationToken = default
    )
    {
        var result = await scenario.Strategy.CompleteAsync(scenario.Context, cancellationToken);
        Assert.False(result.IsSuccess);
        return result.FailureReason;
    }

    [Fact]
    public async Task CompleteAsync_WhenTheProviderAnswersAnError_FailsWithProviderError()
    {
        var parameters = new Dictionary<string, string> { ["error"] = "access_denied" };
        var scenario = CreateScenario(parameters);

        var reason = await FailureAsync(scenario);

        Assert.Equal("provider_error", reason);
    }

    [Fact]
    public async Task CompleteAsync_WhenTheIssuerDiffers_FailsWithIssuerMismatch()
    {
        var parameters = CodeParameters();
        parameters["iss"] = "https://other.example";
        var scenario = CreateScenario(parameters);

        var reason = await FailureAsync(scenario);

        Assert.Equal("issuer_mismatch", reason);
    }

    [Fact]
    public async Task CompleteAsync_WhenTheIssuerIsMissingButAdvertised_FailsWithMissingIssuer()
    {
        var parameters = CodeParameters();
        parameters.Remove("iss");
        var scenario = CreateScenario(parameters);
        var metadata = CreateMetadata();
        var advertised = new OpenIdProviderMetadata
        {
            Issuer = metadata.Issuer,
            AuthorizationEndpoint = metadata.AuthorizationEndpoint,
            AuthorizationResponseIssParameterSupported = true,
        };
        SetupMetadata(scenario, advertised);

        var reason = await FailureAsync(scenario);

        Assert.Equal("missing_issuer", reason);
    }

    [Fact]
    public async Task CompleteAsync_WhenTheMetadataIsMissing_FailsWithInvalidMetadata()
    {
        var scenario = CreateScenario(CodeParameters());
        SetupMetadata(scenario, null);

        var reason = await FailureAsync(scenario);

        Assert.Equal("invalid_metadata", reason);
    }

    [Fact]
    public async Task CompleteAsync_WhenThereIsNoCode_FailsWithInvalidResponse()
    {
        var parameters = CodeParameters();
        parameters.Remove("code");
        var scenario = CreateScenario(parameters);
        var metadata = CreateMetadata();
        SetupMetadata(scenario, metadata);

        var reason = await FailureAsync(scenario);

        Assert.Equal("invalid_response", reason);
    }

    [Fact]
    public async Task CompleteAsync_WhenNoCredentialFitsTheMethod_FailsWithMissingCredential()
    {
        var scenario = CreateScenario(CodeParameters());
        var metadata = CreateMetadata();
        SetupMetadata(scenario, metadata);
        SetupCredentials(scenario, hasKey: false);

        var reason = await FailureAsync(scenario);

        Assert.Equal("missing_credential", reason);
    }

    [Fact]
    public async Task CompleteAsync_WhenTheTokenRequestFails_FailsWithTokenRequestFailed()
    {
        var scenario = CreateScenario(CodeParameters());
        var metadata = CreateMetadata();
        SetupMetadata(scenario, metadata);
        SetupCredentials(scenario, hasKey: true);
        SetupRegistration(scenario);
        var error = new ProtocolError("invalid_grant", 400);
        SetupToken(scenario, new TokenResult(error));

        var reason = await FailureAsync(scenario);

        Assert.Equal("token_request_failed", reason);
    }

    [Fact]
    public async Task CompleteAsync_WhenTheResponseHasNoIdToken_FailsWithTokenRequestFailed()
    {
        var scenario = CreateScenario(CodeParameters());
        var metadata = CreateMetadata();
        SetupMetadata(scenario, metadata);
        SetupCredentials(scenario, hasKey: true);
        SetupRegistration(scenario);
        var response = new TokenResponse { AccessToken = "at" };
        SetupToken(scenario, new TokenResult(response));

        var reason = await FailureAsync(scenario);

        Assert.Equal("token_request_failed", reason);
    }

    [Fact]
    public async Task CompleteAsync_WhenTheIdTokenIsRefused_FailsWithInvalidIdToken()
    {
        var scenario = CreateScenario(CodeParameters());
        var metadata = CreateMetadata();
        SetupMetadata(scenario, metadata);
        SetupCredentials(scenario, hasKey: true);
        SetupRegistration(scenario);
        SetupToken(scenario, CreateTokenResult());
        var refused = new IdTokenValidationResult(
            TokenValidationFailureCodes.InvalidNonce,
            "The nonce does not match."
        );
        SetupValidation(scenario, refused);

        var reason = await FailureAsync(scenario);

        Assert.Equal("invalid_id_token", reason);
    }

    [Fact]
    public async Task CompleteAsync_WhenTheAuthenticationIsTooOld_FailsWithAuthenticationTooOld()
    {
        var scenario = CreateScenario(CodeParameters());
        var metadata = CreateMetadata();
        SetupMetadata(scenario, metadata);
        SetupCredentials(scenario, hasKey: true);
        SetupRegistration(scenario);
        SetupToken(scenario, CreateTokenResult());
        var refused = new IdTokenValidationResult(
            TokenValidationFailureCodes.InvalidAuthTime,
            "The authentication is too old."
        );
        SetupValidation(scenario, refused);

        var reason = await FailureAsync(scenario);

        Assert.Equal("authentication_too_old", reason);
    }

    [Fact]
    public async Task CompleteAsync_WhenTheProviderAnswers_ReturnsTheIdentity()
    {
        var scenario = CreateScenario(CodeParameters());
        var metadata = CreateMetadata();
        SetupMetadata(scenario, metadata);
        SetupCredentials(scenario, hasKey: true);
        SetupRegistration(scenario);
        SetupToken(scenario, CreateTokenResult());
        var payload = Json(
            $$"""
            {"iss":"{{Issuer}}","sub":"u1","aud":"c1","exp":2000000000,"iat":1,"nonce":"n1",
            "auth_time":1700000000,"amr":["pwd","otp"],"azp":"c1","sid":"s","email":"a@b.example",
            "groups":["g1","g2"]}
            """
        );
        SetupValidation(scenario, new IdTokenValidationResult(payload));

        var result = await scenario.Strategy.CompleteAsync(
            scenario.Context,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var identity = result.Identity;
        Assert.Equal("u1", identity.Subject);
        Assert.Equal(Issuer, identity.Issuer);
        var pairs = identity.Claims.Select(claim => $"{claim.Type}={claim.Value}").ToList();
        Assert.Equal(["sub=u1", "email=a@b.example", "groups=g1", "groups=g2"], pairs);
        var authenticationTime = new DateTimeOffset(2023, 11, 14, 22, 13, 20, TimeSpan.Zero);
        Assert.Equal(authenticationTime, identity.AuthenticationTime);
        Assert.Equal<string>(["pwd", "otp"], identity.AuthenticationMethods);
    }

    #endregion

    #region ValidateOptionsChange Tests

    [Fact]
    public void ValidateOptionsChange_WhenTheIssuerChangesWithDependents_IsRefused()
    {
        var strategy = CreateStrategy();

        var error = strategy.ValidateOptionsChange(
            Json(Options("")),
            Json(Options("").Replace("https://idp.example", "https://other.example")),
            hasDependents: true
        );

        Assert.Equal("issuer: cannot change while the connection has federated identities.", error);
    }

    [Fact]
    public void ValidateOptionsChange_WhenTheIssuerChangesWithoutDependents_IsAllowed()
    {
        var strategy = CreateStrategy();

        var error = strategy.ValidateOptionsChange(
            Json(Options("")),
            Json(Options("").Replace("https://idp.example", "https://other.example")),
            hasDependents: false
        );

        Assert.Null(error);
    }

    #endregion

    #region Parse Tests

    [Fact]
    public void Parse_WhenScopesLackOpenId_SendsOpenIdFirst()
    {
        var parsed = OpenIdConnectConnectionOptions.TryParse(
            Json(Options(""","scopes":["email","openid","email"]""")),
            out var options,
            out _
        );

        Assert.True(parsed);
        Assert.NotNull(options);
        Assert.Equal(["openid", "email"], [.. options.Scopes]);
    }

    [Fact]
    public void Parse_WhenScopesAreOmitted_UsesTheDefaults()
    {
        var parsed = OpenIdConnectConnectionOptions.TryParse(
            Json(Options("")),
            out var options,
            out _
        );

        Assert.True(parsed);
        Assert.NotNull(options);
        Assert.Equal(["openid", "profile", "email"], [.. options.Scopes]);
    }

    #endregion
}
