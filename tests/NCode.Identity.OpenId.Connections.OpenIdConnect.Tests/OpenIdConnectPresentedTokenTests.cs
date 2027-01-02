// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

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
using NCode.Jose;
using NCode.Jose.Algorithms;
using NCode.Jose.Credentials;
using NCode.Jwt;
using NCode.Jwt.Issuance;
using NCode.Jwt.Validation;
using NCode.Secrets;
using NCode.Secrets.Collections;
using NCode.Secrets.KeyMaterial;
using NCode.Secrets.Keys;
using Xunit;

namespace NCode.Identity.OpenId.Connections.OpenIdConnect.Tests;

public class OpenIdConnectPresentedTokenTests : BaseTests, IAsyncLifetime
{
    private const string Issuer = "https://idp.example";
    private const string Subject = "user-1";
    private const string Audience = "https://api.example";
    private const string OptionsJson =
        """{"issuer":"https://idp.example","client_id":"c1","client_authentication_method":"client_secret_basic"}""";

    private static JsonElement Json(string json) => JsonSerializer.Deserialize<JsonElement>(json);

    private FakeTimeProvider Clock { get; } =
        new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private ServiceProvider ServiceProvider { get; }
    private RecordingJwtValidator Validator { get; }
    private RSA Rsa { get; } = RSA.Create(2048);
    private RSA OtherRsa { get; } = RSA.Create(2048);
    private SecretKey RsaKey { get; }
    private SecretKey OtherKey { get; }
    private SecretKey ForgedKey { get; }
    private Mock<OpenIdConnectProvider> ProviderMock { get; }
    private ResolvedConnection Connection { get; }
    private OpenIdConnectConnectionStrategy Strategy { get; }
    private Mock<OpenIdContext> ContextMock { get; }

    public OpenIdConnectPresentedTokenTests()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLogging();
        serviceCollection.AddSingleton<TimeProvider>(Clock);
        serviceCollection.AddSecretsLibrary().AddJoseLibrary().AddJwtLibrary();
        ServiceProvider = serviceCollection.BuildServiceProvider();

        var factory = ServiceProvider.GetRequiredService<ISecretKeyFactory>();
        RsaKey = factory.CreateRsa(new KeyMetadata { KeyId = "k1" }, Rsa);
        OtherKey = factory.CreateRsa(new KeyMetadata { KeyId = "k2" }, OtherRsa);
        ForgedKey = factory.CreateRsa(new KeyMetadata { KeyId = "k1" }, OtherRsa);

        var metadataResolver = CreateStrictMock<IProviderMetadataResolver>();
        var keySetResolver = CreateStrictMock<IProviderKeySetResolver>();
        var credentialProvider = CreateStrictMock<IConnectionCredentialProvider>();
        ProviderMock = CreateStrictMock<OpenIdConnectProvider>(
            metadataResolver.Object,
            keySetResolver.Object,
            credentialProvider.Object,
            NullLogger<OpenIdConnectProvider>.Instance
        );

        ContextMock = CreateStrictMock<OpenIdContext>();
        Connection = new ResolvedConnection
        {
            Connection = new ConnectionSignInProjection
            {
                TenantId = "acme",
                ConnectionId = "connection-1",
                Name = "corp",
                Strategy = "oidc",
                DisplayName = "Corp",
                IsEnabled = true,
                Options = Json(OptionsJson),
                Settings = Json("{}"),
            },
            Strategy = CreateStrictMock<IConnectionStrategy>().Object,
            Settings = CreateStrictMock<IReadOnlySettingCollection>().Object,
        };

        var algorithmProvider = ServiceProvider.GetRequiredService<IAlgorithmCollectionProvider>();
        Validator = new RecordingJwtValidator(ServiceProvider.GetRequiredService<IJwtValidator>());
        Strategy = new OpenIdConnectConnectionStrategy(
            CreateStrictMock<IConnectionClaimMappingValidator>().Object,
            ProviderMock.Object,
            CreateStrictMock<ITokenClient>().Object,
            CreateStrictMock<IIdTokenValidator>().Object,
            algorithmProvider,
            Validator,
            Clock
        );
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await ServiceProvider.DisposeAsync();
        Rsa.Dispose();
        OtherRsa.Dispose();
    }

    private ISecretKeyCollection CreateKeys(params SecretKey[] keys) =>
        ServiceProvider.GetRequiredService<ISecretKeyCollectionFactory>().Create(keys);

    private void SetupKeys(ISecretKeyCollection? keys)
    {
        ProviderMock
            .Setup(x =>
                x.GetSigningKeysOrDefaultAsync(
                    Connection,
                    It.IsAny<OpenIdConnectConnectionOptions>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(keys)
            .Verifiable();
    }

    private void SetupRefresh(ISecretKeyCollection? keys)
    {
        ProviderMock
            .Setup(x =>
                x.RefreshSigningKeysOrDefaultAsync(
                    Connection,
                    It.IsAny<OpenIdConnectConnectionOptions>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(keys)
            .Verifiable(Times.Once());
    }

    private async ValueTask<string> IssueAsync(
        SecretKey signingKey,
        TimeSpan issuedOffset,
        string issuer = Issuer,
        Dictionary<string, object>? extraHeaders = null,
        Dictionary<string, object>? extraClaims = null,
        CancellationToken cancellationToken = default
    )
    {
        var issuedAt = Clock.GetUtcNow() + issuedOffset;
        var algorithms = ServiceProvider.GetRequiredService<IAlgorithmCollectionProvider>();
        Assert.True(algorithms.Collection.TryGetSignatureAlgorithm("PS256", out var algorithm));

        var claims = new Dictionary<string, object> { ["sub"] = Subject };
        if (extraClaims is not null)
        {
            foreach (var pair in extraClaims)
            {
                claims[pair.Key] = pair.Value;
            }
        }

        var parameters = new JwtIssuanceParameters
        {
            SigningCredentials = new JoseSigningCredentials(signingKey, algorithm),
            EnsureTokenLifetime = false,
            TokenType = "JWT",
            Issuer = issuer,
            Audiences = [Audience],
            IssuedAt = issuedAt,
            NotBefore = issuedAt,
            Expires = issuedAt + TimeSpan.FromMinutes(2),
            ExtraPayloadClaims = claims,
            ExtraSignatureHeaderClaims = extraHeaders ?? new Dictionary<string, object>(),
        };

        var jwtIssuer = ServiceProvider.GetRequiredService<IJwtIssuer>();
        return await jwtIssuer.IssueAsync(parameters, cancellationToken);
    }

    private static string Encode(object value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        return BinaryTextEncoding.EncodeToString(bytes, BinaryTextFormat.Base64UrlStrict);
    }

    private static Dictionary<string, object> CreateControlClaims(DateTimeOffset issuedAt)
    {
        var issuedAtSeconds = issuedAt.ToUnixTimeSeconds();
        var expiresSeconds = issuedAt.AddMinutes(2).ToUnixTimeSeconds();
        return new Dictionary<string, object>
        {
            ["iss"] = Issuer,
            ["sub"] = Subject,
            ["aud"] = Audience,
            ["iat"] = issuedAtSeconds,
            ["nbf"] = issuedAtSeconds,
            ["exp"] = expiresSeconds,
        };
    }

    private string BuildManualToken(string algorithm, bool sign)
    {
        var header = new Dictionary<string, object> { ["alg"] = algorithm, ["typ"] = "JWT" };
        var payload = CreateControlClaims(Clock.GetUtcNow());

        var encodedHeader = Encode(header);
        var encodedPayload = Encode(payload);
        var signingInput = $"{encodedHeader}.{encodedPayload}";
        if (!sign)
        {
            return $"{signingInput}.";
        }

        var secret = RandomNumberGenerator.GetBytes(32);
        using var hmac = new HMACSHA256(secret);
        var inputBytes = SecureEncoding.ASCII.GetBytes(signingInput);
        var signature = hmac.ComputeHash(inputBytes);
        var encodedSignature = BinaryTextEncoding.EncodeToString(
            signature,
            BinaryTextFormat.Base64UrlStrict
        );
        return $"{signingInput}.{encodedSignature}";
    }

    private ValueTask<PresentedTokenStrategyResult> ValidateAsync(
        string token,
        TimeSpan? clockSkew = null,
        CancellationToken cancellationToken = default
    ) =>
        Strategy.ValidateAsync(
            ContextMock.Object,
            Connection,
            token,
            clockSkew ?? TimeSpan.FromSeconds(5),
            cancellationToken
        );

    private void AssertJwtRefused(string failureCode)
    {
        var exception = Validator.LastResult?.Exception;
        var validationException = Assert.IsAssignableFrom<JwtValidationException>(exception);
        Assert.Equal(failureCode, validationException.FailureCode);
    }

    private sealed class RecordingJwtValidator(IJwtValidator inner) : IJwtValidator
    {
        public JwtValidationResult? LastResult { get; private set; }

        public async ValueTask<JwtValidationResult> ValidateAsync(
            string token,
            JwtValidationParameters parameters,
            CancellationToken cancellationToken = default
        )
        {
            var result = await inner.ValidateAsync(token, parameters, cancellationToken);
            LastResult = result;
            return result;
        }
    }

    #region ValidateAsync Tests

    [Fact]
    public async Task ValidateAsync_WhenTheTokenIsValid_ReturnsTheIdentity()
    {
        var authTime = Clock.GetUtcNow().AddMinutes(-1).ToUnixTimeSeconds();
        var claims = new Dictionary<string, object> { ["auth_time"] = authTime };
        var token = await IssueAsync(RsaKey, TimeSpan.Zero, extraClaims: claims);
        SetupKeys(CreateKeys(RsaKey));

        var result = await ValidateAsync(token);

        Assert.True(result.IsValid);
        var identity = result.Identity;
        Assert.NotNull(identity);
        Assert.Equal(Subject, identity.Subject);
        Assert.Equal(Issuer, identity.Issuer);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(authTime), identity.AuthenticationTime);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheTokenHasNoAuthTime_UsesTheIssuedAt()
    {
        var token = await IssueAsync(RsaKey, TimeSpan.FromSeconds(-30));
        SetupKeys(CreateKeys(RsaKey));

        var result = await ValidateAsync(token);

        Assert.True(result.IsValid);
        var identity = result.Identity;
        Assert.NotNull(identity);
        var authenticationTime = identity.AuthenticationTime;
        Assert.NotNull(authenticationTime);
        var age = Clock.GetUtcNow() - authenticationTime.Value;
        Assert.InRange(age, TimeSpan.FromSeconds(29), TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task ValidateAsync_WhenTheAlgorithmIsNone_Fails()
    {
        var token = BuildManualToken("none", sign: false);
        SetupKeys(CreateKeys(RsaKey));

        var result = await ValidateAsync(token);

        Assert.False(result.IsValid);
        AssertJwtRefused(JwtValidationFailureCodes.AlgorithmNotPermitted);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheAlgorithmIsSymmetric_Fails()
    {
        var token = BuildManualToken("HS256", sign: true);
        SetupKeys(CreateKeys(RsaKey));

        var result = await ValidateAsync(token);

        Assert.False(result.IsValid);
        AssertJwtRefused(JwtValidationFailureCodes.AlgorithmNotPermitted);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheSignatureIsBad_AnswersInvalidSignature()
    {
        var token = await IssueAsync(ForgedKey, TimeSpan.Zero);
        SetupKeys(CreateKeys(RsaKey));

        var result = await ValidateAsync(token);

        Assert.False(result.IsValid);
        Assert.Equal("invalid_signature", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheTokenIsExpired_Fails()
    {
        var token = await IssueAsync(RsaKey, TimeSpan.Zero);
        SetupKeys(CreateKeys(RsaKey));
        Clock.Advance(TimeSpan.FromMinutes(10));

        var result = await ValidateAsync(token);

        Assert.False(result.IsValid);
        Assert.Equal("invalid_token", result.FailureReason);
        AssertJwtRefused(JwtValidationFailureCodes.Expired);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheIssuerIsForeign_Fails()
    {
        var token = await IssueAsync(RsaKey, TimeSpan.Zero, issuer: "https://other.example");
        SetupKeys(CreateKeys(RsaKey));

        var result = await ValidateAsync(token);

        Assert.False(result.IsValid);
        Assert.Equal("invalid_token", result.FailureReason);
        AssertJwtRefused(JwtValidationFailureCodes.InvalidIssuer);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheHeaderEmbedsTheSigningKey_DoesNotUseIt()
    {
        var parameters = OtherRsa.ExportParameters(false);
        var modulus = parameters.Modulus ?? [];
        var exponent = parameters.Exponent ?? [];
        var encodedModulus = BinaryTextEncoding.EncodeToString(
            modulus,
            BinaryTextFormat.Base64UrlStrict
        );
        var encodedExponent = BinaryTextEncoding.EncodeToString(
            exponent,
            BinaryTextFormat.Base64UrlStrict
        );
        var jwk = new Dictionary<string, object>
        {
            ["kty"] = "RSA",
            ["n"] = encodedModulus,
            ["e"] = encodedExponent,
        };
        var headers = new Dictionary<string, object> { ["jwk"] = jwk };
        var token = await IssueAsync(ForgedKey, TimeSpan.Zero, extraHeaders: headers);
        SetupKeys(CreateKeys(RsaKey));

        var result = await ValidateAsync(token);

        Assert.False(result.IsValid);
        Assert.Equal("invalid_signature", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheTokenExpiredWithinTheClockSkew_IsValid()
    {
        var token = await IssueAsync(RsaKey, TimeSpan.Zero);
        SetupKeys(CreateKeys(RsaKey));
        Clock.Advance(TimeSpan.FromSeconds(150));

        var result = await ValidateAsync(token, TimeSpan.FromSeconds(60));

        Assert.True(result.IsValid);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheTokenExpiredBeyondTheClockSkew_Fails()
    {
        var token = await IssueAsync(RsaKey, TimeSpan.Zero);
        SetupKeys(CreateKeys(RsaKey));
        Clock.Advance(TimeSpan.FromSeconds(150));

        var result = await ValidateAsync(token, TimeSpan.FromSeconds(10));

        Assert.False(result.IsValid);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheKeyIdIsUnknown_RefreshesOnceAndVerifies()
    {
        var token = await IssueAsync(OtherKey, TimeSpan.Zero);
        SetupKeys(CreateKeys(RsaKey));
        SetupRefresh(CreateKeys(RsaKey, OtherKey));

        var result = await ValidateAsync(token);

        Assert.True(result.IsValid);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheKeysAreUnavailable_AnswersProviderUnavailable()
    {
        var token = await IssueAsync(RsaKey, TimeSpan.Zero);
        SetupKeys(null);

        var result = await ValidateAsync(token);

        Assert.False(result.IsValid);
        Assert.Equal("provider_unavailable", result.FailureReason);
    }

    #endregion

    #region TryReadIssuer Tests

    [Fact]
    public void TryReadIssuer_WhenTheTokenIsAJws_ReadsTheIssuer()
    {
        var token = BuildManualToken("PS256", sign: false);

        var read = Strategy.TryReadIssuer(token, out var issuer);

        Assert.True(read);
        Assert.Equal(Issuer, issuer);
    }

    [Fact]
    public void TryReadIssuer_WhenTheTokenHasFiveParts_ReturnsFalse()
    {
        var read = Strategy.TryReadIssuer("a.b.c.d.e", out var issuer);

        Assert.False(read);
        Assert.Null(issuer);
    }

    [Fact]
    public void TryReadIssuer_WhenThePayloadIsNotBase64Url_ReturnsFalse()
    {
        var read = Strategy.TryReadIssuer("a.b!.c", out var issuer);

        Assert.False(read);
        Assert.Null(issuer);
    }

    [Fact]
    public void TryReadIssuer_WhenTheTextIsNotAToken_ReturnsFalse()
    {
        var read = Strategy.TryReadIssuer("not a token", out var issuer);

        Assert.False(read);
        Assert.Null(issuer);
    }

    #endregion

    #region NamesIssuer Tests

    [Fact]
    public void NamesIssuer_WhenTheOptionsIssuerMatches_ReturnsTrue()
    {
        var options = Json(OptionsJson);

        var names = Strategy.NamesIssuer(options, Issuer);

        Assert.True(names);
    }

    [Fact]
    public void NamesIssuer_WhenTheOptionsIssuerDiffers_ReturnsFalse()
    {
        var options = Json(OptionsJson);

        var names = Strategy.NamesIssuer(options, "https://other.example");

        Assert.False(names);
    }

    #endregion

    #region GetPresentedTokenOptions Tests

    [Fact]
    public void GetPresentedTokenOptions_WhenTheOptionsListUses_ReadsThem()
    {
        const string json = """
            {"issuer":"https://idp.example","client_id":"c1","client_authentication_method":"client_secret_basic","presented_tokens":{"uses":["subject_token"]}}
            """;

        var options = Strategy.GetPresentedTokenOptions(Json(json));

        Assert.Equal<string>(["subject_token"], options.Uses);
    }

    [Fact]
    public void GetPresentedTokenOptions_WhenTheOptionsDoNotParse_ReturnsEmpty()
    {
        var options = Strategy.GetPresentedTokenOptions(Json("{}"));

        Assert.Same(PresentedTokenOptions.Empty, options);
    }

    #endregion

    #region TokenTypeIdentifiers Property Tests

    [Fact]
    public void TokenTypeIdentifiers_ListsTheThreeIdentifiers()
    {
        var identifiers = Strategy.TokenTypeIdentifiers;

        Assert.Equal(3, identifiers.Count);
        Assert.Contains(OpenIdProtocol.TokenTypeIdentifiers.IdToken, identifiers);
        Assert.Contains(OpenIdProtocol.TokenTypeIdentifiers.AccessToken, identifiers);
        Assert.Contains(OpenIdProtocol.TokenTypeIdentifiers.Jwt, identifiers);
    }

    #endregion
}
