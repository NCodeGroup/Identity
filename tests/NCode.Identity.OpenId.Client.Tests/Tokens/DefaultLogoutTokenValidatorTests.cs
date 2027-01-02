// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Coordination;
using NCode.Identity.OpenId.Client.Tokens;
using NCode.Jose;
using NCode.Jose.Algorithms;
using NCode.Jose.Credentials;
using NCode.Jose.Json;
using NCode.Jwt;
using NCode.Jwt.Issuance;
using NCode.Jwt.Validation;
using NCode.Secrets;
using NCode.Secrets.Collections;
using NCode.Secrets.KeyMaterial;
using NCode.Secrets.Keys;
using Xunit;

namespace NCode.Identity.OpenId.Client.Tests.Tokens;

public class DefaultLogoutTokenValidatorTests : BaseTests, IAsyncLifetime
{
    internal const string Issuer = "https://op.example.test";
    internal const string ClientId = "client-1";
    private const string LogoutEvent = "http://schemas.openid.net/event/backchannel-logout";
    private const string KeyRingName = "client-ring";
    private const string SignatureFailure =
        "The logout token signature could not be verified with the provider's signing keys.";

    private const string Cluster = "test";

    private static CoordinationHostOptions HostOptionsValue { get; } = new() { Cluster = Cluster };

    private static IOptions<CoordinationHostOptions> HostOptions { get; } =
        Microsoft.Extensions.Options.Options.Create(HostOptionsValue);

    private static Revision Revision { get; } = new(1);

    // The validator's clock, which only sets how long a record lives; the tokens' lifetimes are checked on the
    // system's.
    private FakeTimeProvider Time { get; } = new(DateTimeOffset.UtcNow);
    private ServiceProvider ServiceProvider { get; }
    private RSA Rsa { get; } = RSA.Create(2048);
    private RSA EncryptionRsa { get; } = RSA.Create(2048);
    private RSA OtherRsa { get; } = RSA.Create(2048);
    private SecretKey RsaKey { get; }
    private SecretKey EncryptionKey { get; }
    private ClientRegistration Registration { get; } =
        new(Issuer, ClientId, OpenIdProtocol.ClientAuthenticationMethods.PrivateKeyJwt);

    public DefaultLogoutTokenValidatorTests()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLogging();
        serviceCollection.AddSecretsLibrary().AddJoseLibrary().AddJwtLibrary();
        ServiceProvider = serviceCollection.BuildServiceProvider();

        RsaKey = ServiceProvider
            .GetRequiredService<ISecretKeyFactory>()
            .CreateRsa(new KeyMetadata { KeyId = "k1" }, Rsa);
        EncryptionKey = ServiceProvider
            .GetRequiredService<ISecretKeyFactory>()
            .CreateRsa(
                new KeyMetadata { KeyId = "enc-1", Use = SecretKeyUses.Encryption },
                EncryptionRsa
            );
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await ServiceProvider.DisposeAsync();
        Rsa.Dispose();
        EncryptionRsa.Dispose();
        OtherRsa.Dispose();
    }

    private ISecretKeyCollection CreateKeys(params SecretKey[] keys) =>
        ServiceProvider.GetRequiredService<ISecretKeyCollectionFactory>().Create(keys);

    private Mock<IProviderKeySetResolver> CreateKeySetMock()
    {
        var mock = CreateStrictMock<IProviderKeySetResolver>();
        mock.Setup(x =>
                x.GetSigningKeysAsync(
                    Issuer,
                    OpenIdClientTransports.Host,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(CreateKeys(RsaKey))
            .Verifiable();
        return mock;
    }

    private Mock<IClientKeyRingProvider> CreateKeyRingMock(params SecretKey[] keys)
    {
        var mock = CreateStrictMock<IClientKeyRingProvider>();
        mock.Setup(x => x.GetKeyRing(KeyRingName)).Returns(CreateKeys(keys)).Verifiable();
        return mock;
    }

    private Mock<IRecordService> CreateAcceptingRecordService()
    {
        var mock = CreateStrictMock<IRecordService>();
        mock.Setup(x =>
                x.ReadAsync(It.IsAny<CoordinationKey>(), null, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync((StoredRecord?)null)
            .Verifiable();
        return mock;
    }

    // The key of the replay record for the logout token that CreateLogoutTokenAsync builds by default: the issuer
    // Issuer, the client ClientId and the jti "jti-1". Its keyspace, purpose and digest are written out rather than
    // computed, so a change to any of them fails the test.
    private static CoordinationKey ReplayKey { get; } =
        new Keyspace(Cluster, "client").CreateKey(
            "logout_token_jti",
            "e1blluIiAQ-pqlC4h5V6oweT-Jvxw1GSrqyOD12fuu0"
        );

    private DefaultLogoutTokenValidator CreateValidator(
        IProviderMetadataResolver metadataResolver,
        ProviderJwtValidator providerJwtValidator,
        IRecordService recordService
    ) => new(metadataResolver, providerJwtValidator, recordService, HostOptions, Time);

    private ProviderJwtValidator CreateProviderJwtValidator(
        IProviderKeySetResolver keySetResolver,
        IClientKeyRingProvider keyRingProvider
    ) =>
        new(
            ServiceProvider.GetRequiredService<IAlgorithmCollectionProvider>(),
            keySetResolver,
            keyRingProvider,
            ServiceProvider.GetRequiredService<IJwtValidator>()
        );

    private DefaultLogoutTokenValidator CreateValidator(
        Mock<IProviderKeySetResolver>? keySetMock,
        Mock<IRecordService>? recordService = null,
        List<string>? advertised = null,
        Mock<IClientKeyRingProvider>? keyRingMock = null
    )
    {
        var mockMetadata = CreateStrictMock<IProviderMetadataResolver>();
        mockMetadata
            .Setup(x =>
                x.GetMetadataAsync(
                    Issuer,
                    OpenIdClientTransports.Host,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new OpenIdProviderMetadata
                {
                    Issuer = Issuer,
                    IdTokenSigningAlgValuesSupported = advertised,
                }
            )
            .Verifiable();

        keySetMock ??= CreateStrictMock<IProviderKeySetResolver>();
        keyRingMock ??= CreateStrictMock<IClientKeyRingProvider>();
        recordService ??= CreateStrictMock<IRecordService>();

        var providerJwtValidator = CreateProviderJwtValidator(
            keySetMock.Object,
            keyRingMock.Object
        );
        return CreateValidator(mockMetadata.Object, providerJwtValidator, recordService.Object);
    }

    private JoseEncryptionCredentials CreateEncryptionCredentials(
        SecretKey key,
        string keyManagement = "RSA-OAEP-256",
        string contentEncryption = "A128CBC-HS256"
    )
    {
        var algorithms = ServiceProvider
            .GetRequiredService<IAlgorithmCollectionProvider>()
            .Collection;
        Assert.True(algorithms.TryGetKeyManagementAlgorithm(keyManagement, out var management));
        Assert.True(
            algorithms.TryGetAuthenticatedEncryptionAlgorithm(
                contentEncryption,
                out var authenticatedEncryption
            )
        );

        return new JoseEncryptionCredentials(key, management, authenticatedEncryption);
    }

    private async ValueTask<string> CreateLogoutTokenAsync(
        LogoutTokenTestOptions options,
        CancellationToken cancellationToken
    )
    {
        var issuedAt = DateTimeOffset.UtcNow + (options.IssuedOffset ?? TimeSpan.Zero);
        var claims = new Dictionary<string, object>();
        if (options.IncludeSub)
            claims["sub"] = "user-1";
        if (options.IncludeSid)
            claims["sid"] = "sid-1";
        if (options.IncludeJti)
            claims["jti"] = options.Jti;
        if (options.IncludeEvents)
            claims["events"] = new Dictionary<string, object>
            {
                [LogoutEvent] = new Dictionary<string, object>(),
            };
        if (options.ExtraClaims is not null)
        {
            foreach (var (name, value) in options.ExtraClaims)
                claims[name] = value;
        }

        Assert.True(
            ServiceProvider
                .GetRequiredService<IAlgorithmCollectionProvider>()
                .Collection.TryGetSignatureAlgorithm("PS256", out var algorithm)
        );

        var parameters = new JwtIssuanceParameters
        {
            SigningCredentials = new JoseSigningCredentials(
                options.SigningKey ?? RsaKey,
                algorithm
            ),
            EnsureTokenLifetime = false,
            TokenType = options.TokenType,
            Issuer = options.Issuer,
            Audiences = options.Audiences ?? [options.Audience],
            IssuedAt = issuedAt,
            NotBefore = issuedAt,
            Expires =
                options.ExtraClaims is not null && options.ExtraClaims.ContainsKey("exp")
                    ? null
                    : issuedAt + (options.Lifetime ?? TimeSpan.FromMinutes(2)),
            ExtraPayloadClaims = claims,
            EncryptionCredentials = options.EncryptionCredentials,
            ExtraEncryptionHeaderClaims = options.ExtraEncryptionHeaderClaims,
        };

        return await ServiceProvider
            .GetRequiredService<IJwtIssuer>()
            .IssueAsync(parameters, cancellationToken);
    }

    private static ClientRegistration CreateEncryptingRegistration(
        IReadOnlyList<string>? keyManagementAlgorithms = null,
        IReadOnlyList<string>? contentEncryptionAlgorithms = null,
        string? keyRing = KeyRingName
    ) =>
        new(Issuer, ClientId, OpenIdProtocol.ClientAuthenticationMethods.PrivateKeyJwt)
        {
            IdTokenKeyManagementAlgorithms = keyManagementAlgorithms ?? ["RSA-OAEP-256"],
            IdTokenContentEncryptionAlgorithms = contentEncryptionAlgorithms,
            KeyRing = keyRing,
        };

    private static ClientRegistration CreateRegistration(
        IReadOnlyList<string> idTokenSigningAlgorithms
    ) =>
        new(Issuer, ClientId, OpenIdProtocol.ClientAuthenticationMethods.PrivateKeyJwt)
        {
            IdTokenSigningAlgorithms = idTokenSigningAlgorithms,
        };

    private async ValueTask<LogoutTokenValidationResult> ValidateAsync(
        DefaultLogoutTokenValidator validator,
        string logoutToken,
        LogoutTokenValidateOptions options,
        CancellationToken cancellationToken
    ) =>
        await validator.ValidateAsync(
            options.Registration ?? Registration,
            new LogoutTokenValidationRequest { LogoutToken = logoutToken },
            cancellationToken
        );

    #region ValidateAsync Tests

    [Fact]
    public async Task ValidateAsync_WhenValid_ReturnsIdentifiers()
    {
        var validator = CreateValidator(CreateKeySetMock(), CreateAcceptingRecordService());
        var expected = DateTimeOffset.UtcNow.AddMinutes(2);
        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions(),
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions(),
            CancellationToken.None
        );

        Assert.True(result.IsValid, result.FailureReason);
        Assert.Null(result.FailureCode);
        Assert.Equal(Issuer, result.Issuer);
        Assert.Equal("jti-1", result.TokenId);
        Assert.Equal("user-1", result.Subject);
        Assert.Equal("sid-1", result.SessionId);
        Assert.InRange((result.ExpiresAt - expected).TotalSeconds, -5, 5);
    }

    [Fact]
    public async Task ValidateAsync_WhenEncryptedToTheClient_ReturnsIdentifiers()
    {
        var validator = CreateValidator(
            CreateKeySetMock(),
            CreateAcceptingRecordService(),
            keyRingMock: CreateKeyRingMock(EncryptionKey)
        );
        var credentials = CreateEncryptionCredentials(EncryptionKey);
        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions { EncryptionCredentials = credentials },
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions { Registration = CreateEncryptingRegistration() },
            CancellationToken.None
        );

        Assert.True(result.IsValid, result.FailureReason);
        Assert.Null(result.FailureCode);
        Assert.Equal("jti-1", result.TokenId);
        Assert.Equal("user-1", result.Subject);
        Assert.Equal("sid-1", result.SessionId);
    }

    [Fact]
    public async Task ValidateAsync_WhenEncryptionIsRegisteredAndTokenIsOnlySigned_FailsWithInvalidToken()
    {
        var validator = CreateValidator(
            CreateKeySetMock(),
            keyRingMock: CreateKeyRingMock(EncryptionKey)
        );
        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions(),
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions { Registration = CreateEncryptingRegistration() },
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.InvalidToken, result.FailureCode);
        Assert.Equal(
            "The logout token is not encrypted, but the client registered ID-token encryption.",
            result.FailureReason
        );
    }

    [Fact]
    public async Task ValidateAsync_WhenEncryptedAndNoEncryptionIsRegistered_FailsWithAlgorithmNotPermitted()
    {
        var validator = CreateValidator(null);
        var credentials = CreateEncryptionCredentials(EncryptionKey);
        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions { EncryptionCredentials = credentials },
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions(),
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.AlgorithmNotPermitted, result.FailureCode);
    }

    [Fact]
    public async Task ValidateAsync_WhenEncryptedToAnotherKey_FailsWithDecryptionFailed()
    {
        var otherKey = ServiceProvider
            .GetRequiredService<ISecretKeyFactory>()
            .CreateRsa(
                new KeyMetadata { KeyId = "enc-2", Use = SecretKeyUses.Encryption },
                OtherRsa
            );
        var validator = CreateValidator(null, keyRingMock: CreateKeyRingMock(otherKey));
        var credentials = CreateEncryptionCredentials(EncryptionKey);
        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions { EncryptionCredentials = credentials },
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions { Registration = CreateEncryptingRegistration() },
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.DecryptionFailed, result.FailureCode);
        Assert.Equal(
            "The logout token could not be decrypted with the client's keys.",
            result.FailureReason
        );
        Assert.DoesNotContain(logoutToken, result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenEnclosedSignatureIsInvalid_FailsWithInvalidSignature()
    {
        var otherSigningKey = ServiceProvider
            .GetRequiredService<ISecretKeyFactory>()
            .CreateRsa(new KeyMetadata { KeyId = "k1" }, OtherRsa);
        var validator = CreateValidator(
            CreateKeySetMock(),
            keyRingMock: CreateKeyRingMock(EncryptionKey)
        );
        var credentials = CreateEncryptionCredentials(EncryptionKey);
        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions
            {
                SigningKey = otherSigningKey,
                EncryptionCredentials = credentials,
            },
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions { Registration = CreateEncryptingRegistration() },
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.InvalidSignature, result.FailureCode);
        Assert.Equal(SignatureFailure, result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenReplicatedIssuerDiffers_FailsWithInvalidReplicatedClaim()
    {
        var validator = CreateValidator(
            CreateKeySetMock(),
            keyRingMock: CreateKeyRingMock(EncryptionKey)
        );
        var credentials = CreateEncryptionCredentials(EncryptionKey);
        var headerClaims = new Dictionary<string, object>
        {
            [JoseClaimNames.Payload.Iss] = "https://evil.example.test",
        };
        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions
            {
                EncryptionCredentials = credentials,
                ExtraEncryptionHeaderClaims = headerClaims,
            },
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions { Registration = CreateEncryptingRegistration() },
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.InvalidReplicatedClaim, result.FailureCode);
        Assert.Equal(
            "The logout token is invalid: The 'iss' the JWE header replicates is not the payload's claim.",
            result.FailureReason
        );
    }

    [Fact]
    public async Task ValidateAsync_WhenReplicatedIssuerMatches_ReturnsIdentifiers()
    {
        var validator = CreateValidator(
            CreateKeySetMock(),
            CreateAcceptingRecordService(),
            keyRingMock: CreateKeyRingMock(EncryptionKey)
        );
        var credentials = CreateEncryptionCredentials(EncryptionKey);
        var headerClaims = new Dictionary<string, object> { ["iss"] = Issuer };
        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions
            {
                EncryptionCredentials = credentials,
                ExtraEncryptionHeaderClaims = headerClaims,
            },
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions { Registration = CreateEncryptingRegistration() },
            CancellationToken.None
        );

        Assert.True(result.IsValid, result.FailureReason);
        Assert.Null(result.FailureCode);
        Assert.Equal("jti-1", result.TokenId);
    }

    [Fact]
    public async Task ValidateAsync_WhenReplicatedAudienceDiffers_FailsWithInvalidReplicatedClaim()
    {
        var keySetMock = CreateKeySetMock();
        var keyRingMock = CreateKeyRingMock(EncryptionKey);
        var validator = CreateValidator(keySetMock, keyRingMock: keyRingMock);
        var credentials = CreateEncryptionCredentials(EncryptionKey);
        var headerClaims = new Dictionary<string, object>
        {
            [JoseClaimNames.Payload.Aud] = "other-client",
        };
        var tokenOptions = new LogoutTokenTestOptions
        {
            EncryptionCredentials = credentials,
            ExtraEncryptionHeaderClaims = headerClaims,
        };
        var logoutToken = await CreateLogoutTokenAsync(tokenOptions, CancellationToken.None);
        var registration = CreateEncryptingRegistration();
        var validateOptions = new LogoutTokenValidateOptions { Registration = registration };

        var result = await ValidateAsync(
            validator,
            logoutToken,
            validateOptions,
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.InvalidReplicatedClaim, result.FailureCode);
        Assert.Equal(
            "The logout token is invalid: The 'aud' the JWE header replicates is not the payload's claim.",
            result.FailureReason
        );
    }

    [Fact]
    public async Task ValidateAsync_WhenReplicatedIssuerIsNotAString_FailsWithInvalidReplicatedClaim()
    {
        var keySetMock = CreateKeySetMock();
        var keyRingMock = CreateKeyRingMock(EncryptionKey);
        var validator = CreateValidator(keySetMock, keyRingMock: keyRingMock);
        var credentials = CreateEncryptionCredentials(EncryptionKey);
        var headerClaims = new Dictionary<string, object> { [JoseClaimNames.Payload.Iss] = 42 };
        var tokenOptions = new LogoutTokenTestOptions
        {
            EncryptionCredentials = credentials,
            ExtraEncryptionHeaderClaims = headerClaims,
        };
        var logoutToken = await CreateLogoutTokenAsync(tokenOptions, CancellationToken.None);
        var registration = CreateEncryptingRegistration();
        var validateOptions = new LogoutTokenValidateOptions { Registration = registration };

        var result = await ValidateAsync(
            validator,
            logoutToken,
            validateOptions,
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.InvalidReplicatedClaim, result.FailureCode);
        Assert.Equal(
            "The logout token is invalid: The 'iss' the JWE header replicates is not the payload's claim.",
            result.FailureReason
        );
    }

    [Fact]
    public async Task ValidateAsync_WhenIssuerDiffers_Fails()
    {
        var validator = CreateValidator(CreateKeySetMock());

        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions { Issuer = "https://evil.example.test" },
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions(),
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.InvalidIssuer, result.FailureCode);
    }

    [Fact]
    public async Task ValidateAsync_WhenAudienceLacksTheClient_Fails()
    {
        var validator = CreateValidator(CreateKeySetMock());

        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions { Audience = "other-client" },
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions(),
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.InvalidAudience, result.FailureCode);
    }

    [Fact]
    public async Task ValidateAsync_WhenAudienceHoldsAnUntrustedAudience_Fails()
    {
        var keySetMock = CreateKeySetMock();
        var validator = CreateValidator(keySetMock);

        var tokenOptions = new LogoutTokenTestOptions { Audiences = [ClientId, "other-client"] };
        var logoutToken = await CreateLogoutTokenAsync(tokenOptions, CancellationToken.None);

        var validateOptions = new LogoutTokenValidateOptions();
        var result = await ValidateAsync(
            validator,
            logoutToken,
            validateOptions,
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.InvalidAudience, result.FailureCode);
        Assert.Equal(
            "The logout token is invalid: The claim 'aud' holds an audience that is not trusted.",
            result.FailureReason
        );
    }

    [Fact]
    public async Task ValidateAsync_WhenExpired_Fails()
    {
        var validator = CreateValidator(CreateKeySetMock());

        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions { IssuedOffset = TimeSpan.FromMinutes(-20) },
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions(),
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.Expired, result.FailureCode);
    }

    [Fact]
    public async Task ValidateAsync_WhenIssuedInTheFuture_Fails()
    {
        var validator = CreateValidator(CreateKeySetMock());

        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions { IssuedOffset = TimeSpan.FromHours(1) },
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions(),
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.NotYetValid, result.FailureCode);
    }

    [Fact]
    public async Task ValidateAsync_WhenLifetimeExceedsTheMaximum_Fails()
    {
        var validator = CreateValidator(CreateKeySetMock());

        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions { Lifetime = TimeSpan.FromMinutes(30) },
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions(),
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.InvalidLifetime, result.FailureCode);
    }

    [Fact]
    public async Task ValidateAsync_WhenExpIsOutOfRange_FailsWithInvalidLifetime()
    {
        var validator = CreateValidator(CreateKeySetMock());

        var claims = new Dictionary<string, object> { ["exp"] = 1e300 };
        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions { ExtraClaims = claims },
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions(),
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.InvalidLifetime, result.FailureCode);
    }

    [Fact]
    public async Task ValidateAsync_WhenTypeIsJwt_Fails()
    {
        var validator = CreateValidator(CreateKeySetMock());

        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions { TokenType = JoseTokenTypes.Jwt },
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions(),
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.InvalidTokenType, result.FailureCode);
        Assert.Equal(
            "The logout token is invalid: The 'typ' header parameter 'JWT' is invalid because it does not match any of the expected token types.",
            result.FailureReason
        );
    }

    [Fact]
    public async Task ValidateAsync_WhenUntyped_ReturnsPayload()
    {
        var validator = CreateValidator(CreateKeySetMock(), CreateAcceptingRecordService());

        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions { TokenType = string.Empty },
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions(),
            CancellationToken.None
        );

        Assert.True(result.IsValid, result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenProviderAdvertisesOnlySymmetricAlgorithm_Fails()
    {
        var validator = CreateValidator(null, advertised: ["HS256"]);
        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions(),
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions(),
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.AlgorithmNotPermitted, result.FailureCode);
        Assert.StartsWith("No logout-token signing algorithm", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenRegistrationPermitsOnlyAnotherAlgorithm_Fails()
    {
        var validator = CreateValidator(null);
        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions(),
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions { Registration = CreateRegistration(["RS256"]) },
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.AlgorithmNotPermitted, result.FailureCode);
    }

    [Fact]
    public async Task ValidateAsync_WhenSignatureIsTampered_FailsWithoutTokenText()
    {
        var validator = CreateValidator(CreateKeySetMock());
        var token = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions(),
            CancellationToken.None
        );
        var segments = token.Split('.');
        var signature = segments[2];
        segments[2] = (signature[0] == 'A' ? 'B' : 'A') + signature[1..];
        var tampered = string.Join('.', segments);

        var result = await ValidateAsync(
            validator,
            tampered,
            new LogoutTokenValidateOptions(),
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.InvalidSignature, result.FailureCode);
        Assert.Equal(SignatureFailure, result.FailureReason);
        Assert.DoesNotContain(tampered, result.FailureReason);
        Assert.DoesNotContain(token, result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenEmpty_Fails()
    {
        var recordService = CreateStrictMock<IRecordService>();
        var validator = CreateRecordingValidator(recordService);

        var result = await ValidateAsync(
            validator,
            string.Empty,
            new LogoutTokenValidateOptions(),
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.InvalidToken, result.FailureCode);
        Assert.Equal("The logout token is empty.", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenSubAndSidAreMissing_Fails()
    {
        var validator = CreateValidator(CreateKeySetMock());

        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions { IncludeSub = false, IncludeSid = false },
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions(),
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.MissingRequiredClaim, result.FailureCode);
        Assert.Equal(
            "The logout token is invalid: None of the claims 'sub', 'sid' is present.",
            result.FailureReason
        );
    }

    [Fact]
    public async Task ValidateAsync_WhenOnlySid_ReturnsPayload()
    {
        var validator = CreateValidator(CreateKeySetMock(), CreateAcceptingRecordService());

        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions { IncludeSub = false },
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions(),
            CancellationToken.None
        );

        Assert.True(result.IsValid, result.FailureReason);
        Assert.Null(result.Subject);
        Assert.Equal("sid-1", result.SessionId);
    }

    [Fact]
    public async Task ValidateAsync_WhenOnlySub_ReturnsPayload()
    {
        var validator = CreateValidator(CreateKeySetMock(), CreateAcceptingRecordService());

        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions { IncludeSid = false },
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions(),
            CancellationToken.None
        );

        Assert.True(result.IsValid, result.FailureReason);
        Assert.Equal("user-1", result.Subject);
        Assert.Null(result.SessionId);
    }

    [Fact]
    public async Task ValidateAsync_WhenSessionRequiredAndSidIsMissing_Fails()
    {
        var validator = CreateValidator(CreateKeySetMock());
        var registration = new ClientRegistration(
            Issuer,
            ClientId,
            OpenIdProtocol.ClientAuthenticationMethods.PrivateKeyJwt
        )
        {
            BackchannelLogoutSessionRequired = true,
        };

        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions { IncludeSid = false },
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions { Registration = registration },
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.MissingRequiredClaim, result.FailureCode);
        Assert.Equal(
            "The logout token has no 'sid' claim, which the client requires.",
            result.FailureReason
        );
    }

    [Fact]
    public async Task ValidateAsync_WhenSidIsNotAString_Fails()
    {
        var validator = CreateValidator(CreateKeySetMock());

        var claims = new Dictionary<string, object> { ["sid"] = 42 };
        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions { ExtraClaims = claims },
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions(),
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.InvalidClaim, result.FailureCode);
        Assert.Equal(
            "The logout token is invalid: The claim 'sid' is not a JSON String.",
            result.FailureReason
        );
    }

    [Fact]
    public async Task ValidateAsync_WhenSubIsNotAString_FailsWithInvalidClaim()
    {
        var validator = CreateValidator(CreateKeySetMock());

        var claims = new Dictionary<string, object> { ["sub"] = 42 };
        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions { ExtraClaims = claims },
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions(),
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.InvalidClaim, result.FailureCode);
        Assert.Equal(
            "The logout token is invalid: The claim 'sub' is not a JSON String.",
            result.FailureReason
        );
    }

    private const string EventsFailure =
        "The logout token is invalid: The claim 'events' is missing, or is not a JSON object of event objects each named once.";

    [Fact]
    public async Task ValidateAsync_WhenEventsIsMissing_Fails()
    {
        var validator = CreateValidator(CreateKeySetMock());

        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions { IncludeEvents = false },
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions(),
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.InvalidEvents, result.FailureCode);
        Assert.Equal(EventsFailure, result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenEventsLacksTheLogoutEvent_Fails()
    {
        var validator = CreateValidator(CreateKeySetMock());

        var claims = new Dictionary<string, object>
        {
            ["events"] = new Dictionary<string, object>
            {
                ["other"] = new Dictionary<string, object>(),
            },
        };
        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions { ExtraClaims = claims },
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions(),
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.InvalidEvents, result.FailureCode);
        Assert.Equal(
            $"The logout token is invalid: The claim 'events' lacks the event '{LogoutEvent}'.",
            result.FailureReason
        );
    }

    [Fact]
    public async Task ValidateAsync_WhenLogoutEventIsNotAnObject_Fails()
    {
        var validator = CreateValidator(CreateKeySetMock());

        var claims = new Dictionary<string, object>
        {
            ["events"] = new Dictionary<string, object> { [LogoutEvent] = "x" },
        };
        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions { ExtraClaims = claims },
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions(),
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.InvalidEvents, result.FailureCode);
        Assert.Equal(EventsFailure, result.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenNonceIsPresent_Fails()
    {
        var validator = CreateValidator(CreateKeySetMock());

        var claims = new Dictionary<string, object> { ["nonce"] = "n" };
        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions { ExtraClaims = claims },
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions(),
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.ProhibitedClaim, result.FailureCode);
        Assert.Equal(
            "The logout token is invalid: The claim 'nonce' is prohibited.",
            result.FailureReason
        );
    }

    [Fact]
    public async Task ValidateAsync_WhenJtiIsMissing_Fails()
    {
        var validator = CreateValidator(CreateKeySetMock());

        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions { IncludeJti = false },
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions(),
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.MissingRequiredClaim, result.FailureCode);
        Assert.Equal(
            "The logout token is invalid: The claim 'jti' is missing.",
            result.FailureReason
        );
    }

    [Fact]
    public async Task ValidateAsync_WhenAlreadyRecorded_FailsAsReplayed()
    {
        var recordService = CreateStrictMock<IRecordService>();
        var record = new StoredRecord(ReplayKey, ReadOnlyMemory<byte>.Empty, Revision);
        recordService
            .Setup(x => x.ReadAsync(ReplayKey, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(record)
            .Verifiable();
        var keySetMock = CreateKeySetMock();
        var validator = CreateValidator(keySetMock, recordService);
        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions(),
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions(),
            CancellationToken.None
        );

        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.TokenReplayed, result.FailureCode);
        Assert.Equal("The logout token has already been handled.", result.FailureReason);
    }

    private static void SetupLookups(
        Mock<IRecordService> recordService,
        List<CoordinationKey> lookups
    ) =>
        recordService
            .Setup(x =>
                x.ReadAsync(It.IsAny<CoordinationKey>(), null, It.IsAny<CancellationToken>())
            )
            .Callback<CoordinationKey, OperationOptions?, CancellationToken>(
                (key, _, _) => lookups.Add(key)
            )
            .ReturnsAsync((StoredRecord?)null)
            .Verifiable();

    private static void SetupRecords(
        Mock<IRecordService> recordService,
        List<(CoordinationKey Key, RecordLifetime Lifetime)> records,
        bool added = true
    )
    {
        var result = added ? RecordWriteResult.Written(Revision) : RecordWriteResult.Conflict;
        recordService
            .Setup(x =>
                x.CreateAsync(
                    It.IsAny<CoordinationKey>(),
                    It.Is<ReadOnlyMemory<byte>>(value => value.IsEmpty),
                    It.IsAny<RecordLifetime>(),
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<
                CoordinationKey,
                ReadOnlyMemory<byte>,
                RecordLifetime,
                OperationOptions?,
                CancellationToken
            >((key, _, lifetime, _, _) => records.Add((key, lifetime)))
            .ReturnsAsync(result)
            .Verifiable();
    }

    private DefaultLogoutTokenValidator CreateRecordingValidator(Mock<IRecordService> recordService)
    {
        var metadataResolver = CreateStrictMock<IProviderMetadataResolver>().Object;
        var keySetResolver = CreateStrictMock<IProviderKeySetResolver>().Object;
        var keyRingProvider = CreateStrictMock<IClientKeyRingProvider>().Object;
        var providerJwtValidator = CreateProviderJwtValidator(keySetResolver, keyRingProvider);
        return CreateValidator(metadataResolver, providerJwtValidator, recordService.Object);
    }

    [Fact]
    public async Task ValidateAsync_WhenValid_LooksUpTheScopedJtiWithoutRecordingIt()
    {
        var lookups = new List<CoordinationKey>();
        var recordService = CreateStrictMock<IRecordService>();
        SetupLookups(recordService, lookups);
        recordService
            .Setup(x =>
                x.CreateAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<RecordLifetime>(),
                    It.IsAny<OperationOptions?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Verifiable(Times.Never());
        var keySetMock = CreateKeySetMock();
        var validator = CreateValidator(keySetMock, recordService);
        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions(),
            CancellationToken.None
        );

        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions(),
            CancellationToken.None
        );

        Assert.True(result.IsValid, result.FailureReason);
        var lookup = Assert.Single(lookups);
        Assert.Equal(ReplayKey, lookup);
    }

    [Fact]
    public async Task ValidateAsync_WhenCancelled_ThrowsOperationCanceledException()
    {
        var mockKeySet = CreateStrictMock<IProviderKeySetResolver>();
        mockKeySet
            .Setup(x =>
                x.GetSigningKeysAsync(
                    Issuer,
                    OpenIdClientTransports.Host,
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new OperationCanceledException())
            .Verifiable();
        var validator = CreateValidator(mockKeySet);
        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions(),
            CancellationToken.None
        );

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await ValidateAsync(
                validator,
                logoutToken,
                new LogoutTokenValidateOptions(),
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task ValidateAsync_WhenKeySetResolverThrows_Throws()
    {
        var mockKeySet = CreateStrictMock<IProviderKeySetResolver>();
        mockKeySet
            .Setup(x =>
                x.GetSigningKeysAsync(
                    Issuer,
                    OpenIdClientTransports.Host,
                    It.IsAny<CancellationToken>()
                )
            )
            .Throws(new OpenIdProviderException("jwks unavailable"))
            .Verifiable();
        var validator = CreateValidator(mockKeySet);
        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions(),
            CancellationToken.None
        );

        await Assert.ThrowsAsync<OpenIdProviderException>(async () =>
            await ValidateAsync(
                validator,
                logoutToken,
                new LogoutTokenValidateOptions(),
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task ValidateAsync_WhenAnotherNodeRecordedTheToken_FailsAsReplayed()
    {
        await using var services = CreateCoordinationServices();
        var recordService = services.GetRequiredService<IRecordService>();
        var nodeA = CreateNode(recordService);
        var nodeB = CreateNode(recordService);
        var tokenOptions = new LogoutTokenTestOptions();
        var logoutToken = await CreateLogoutTokenAsync(tokenOptions, CancellationToken.None);
        var options = new LogoutTokenValidateOptions();
        var handled = await ValidateAsync(nodeA, logoutToken, options, CancellationToken.None);
        Assert.True(handled.IsValid, handled.FailureReason);
        var recorded = await nodeA.TryRecordHandledAsync(
            Registration,
            handled,
            CancellationToken.None
        );
        Assert.True(recorded);

        var replayed = await ValidateAsync(nodeB, logoutToken, options, CancellationToken.None);

        Assert.False(replayed.IsValid);
        Assert.Equal(TokenValidationFailureCodes.TokenReplayed, replayed.FailureCode);
        Assert.Equal("The logout token has already been handled.", replayed.FailureReason);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheReplayReadFails_Throws()
    {
        var recordService = CreateStrictMock<IRecordService>();
        recordService
            .Setup(x =>
                x.ReadAsync(It.IsAny<CoordinationKey>(), null, It.IsAny<CancellationToken>())
            )
            .Throws(new InvalidOperationException("store unavailable"))
            .Verifiable();
        var validator = CreateValidator(CreateKeySetMock(), recordService);
        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions(),
            CancellationToken.None
        );

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await ValidateAsync(
                validator,
                logoutToken,
                new LogoutTokenValidateOptions(),
                CancellationToken.None
            )
        );
    }

    #endregion

    #region TryRecordHandledAsync Tests

    [Fact]
    public async Task TryRecordHandledAsync_WhenValid_RecordsTheLookedUpKeyUntilExpiryPlusSkew()
    {
        var lookups = new List<CoordinationKey>();
        var records = new List<(CoordinationKey Key, RecordLifetime Lifetime)>();
        var recordService = CreateStrictMock<IRecordService>();
        SetupLookups(recordService, lookups);
        SetupRecords(recordService, records);
        var keySetMock = CreateKeySetMock();
        var validator = CreateValidator(keySetMock, recordService);
        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions(),
            CancellationToken.None
        );
        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions(),
            CancellationToken.None
        );
        Assert.True(result.IsValid, result.FailureReason);

        var recorded = await validator.TryRecordHandledAsync(
            Registration,
            result,
            CancellationToken.None
        );

        Assert.True(recorded);
        var record = Assert.Single(records);
        Assert.Equal(lookups[0], record.Key);
        var now = Time.GetUtcNow();
        var expectedDuration = result.ExpiresAt + TimeSpan.FromMinutes(5) - now;
        Assert.Equal(expectedDuration, record.Lifetime.TimeToLive?.Duration);
    }

    [Fact]
    public async Task TryRecordHandledAsync_WhenAlreadyRecorded_ReturnsFalse()
    {
        var lookups = new List<CoordinationKey>();
        var records = new List<(CoordinationKey Key, RecordLifetime Lifetime)>();
        var recordService = CreateStrictMock<IRecordService>();
        SetupLookups(recordService, lookups);
        SetupRecords(recordService, records, added: false);
        var keySetMock = CreateKeySetMock();
        var validator = CreateValidator(keySetMock, recordService);
        var logoutToken = await CreateLogoutTokenAsync(
            new LogoutTokenTestOptions(),
            CancellationToken.None
        );
        var result = await ValidateAsync(
            validator,
            logoutToken,
            new LogoutTokenValidateOptions(),
            CancellationToken.None
        );
        Assert.True(result.IsValid, result.FailureReason);

        var recorded = await validator.TryRecordHandledAsync(
            Registration,
            result,
            CancellationToken.None
        );

        Assert.False(recorded);
    }

    [Fact]
    public async Task TryRecordHandledAsync_WhenJtiOrIssuerDiffers_RecordsADifferentKey()
    {
        var records = new List<(CoordinationKey Key, RecordLifetime Lifetime)>();
        var recordService = CreateStrictMock<IRecordService>();
        SetupRecords(recordService, records);
        var validator = CreateRecordingValidator(recordService);
        var payload = JsonElements.EmptyObject;
        var expiresAt = DateTimeOffset.UtcNow.AddMinutes(2);

        foreach (
            var (issuer, jti) in new[]
            {
                (Issuer, "jti-1"),
                (Issuer, "jti-2"),
                (Issuer, "jti-1"),
                ("https://other.example.test", "jti-1"),
            }
        )
        {
            await validator.TryRecordHandledAsync(
                Registration,
                new LogoutTokenValidationResult(payload, issuer, jti, expiresAt, "user-1", null),
                CancellationToken.None
            );
        }

        Assert.Equal(4, records.Count);
        Assert.NotEqual(records[0].Key, records[1].Key);
        Assert.Equal(records[0].Key, records[2].Key);
        Assert.NotEqual(records[0].Key, records[3].Key);
    }

    [Fact]
    public async Task TryRecordHandledAsync_WhenTheReplayWindowHasPassed_ReturnsFalseWithoutARecord()
    {
        // A strict mock without setups, so a record would fail the test.
        var recordService = CreateStrictMock<IRecordService>();
        var validator = CreateRecordingValidator(recordService);
        var payload = JsonElements.EmptyObject;
        var now = Time.GetUtcNow();
        var expiresAt = now - TimeSpan.FromMinutes(5);
        var result = new LogoutTokenValidationResult(
            payload,
            Issuer,
            "jti-1",
            expiresAt,
            "user-1",
            null
        );

        var recorded = await validator.TryRecordHandledAsync(
            Registration,
            result,
            CancellationToken.None
        );

        Assert.False(recorded);
    }

    [Fact]
    public async Task TryRecordHandledAsync_WhenTheTokenExpiredWithinTheSkew_RecordsForTheRestOfTheWindow()
    {
        var records = new List<(CoordinationKey Key, RecordLifetime Lifetime)>();
        var recordService = CreateStrictMock<IRecordService>();
        SetupRecords(recordService, records);
        var validator = CreateRecordingValidator(recordService);
        var now = Time.GetUtcNow();
        var result = new LogoutTokenValidationResult(
            JsonElements.EmptyObject,
            Issuer,
            "jti-1",
            now - TimeSpan.FromMinutes(4),
            "user-1",
            null
        );

        var recorded = await validator.TryRecordHandledAsync(
            Registration,
            result,
            CancellationToken.None
        );

        Assert.True(recorded);
        var record = Assert.Single(records);
        Assert.Equal(TimeSpan.FromMinutes(1), record.Lifetime.TimeToLive?.Duration);
    }

    [Fact]
    public async Task TryRecordHandledAsync_WhenTheExpiryIsYearsAway_RecordsForTheLongestTimeToLive()
    {
        var records = new List<(CoordinationKey Key, RecordLifetime Lifetime)>();
        var recordService = CreateStrictMock<IRecordService>();
        SetupRecords(recordService, records);
        var validator = CreateRecordingValidator(recordService);
        var payload = JsonElements.EmptyObject;
        var now = Time.GetUtcNow();
        var expiresAt = now.AddYears(5);
        var result = new LogoutTokenValidationResult(
            payload,
            Issuer,
            "jti-1",
            expiresAt,
            "user-1",
            null
        );

        var recorded = await validator.TryRecordHandledAsync(
            Registration,
            result,
            CancellationToken.None
        );

        Assert.True(recorded);
        var record = Assert.Single(records);
        Assert.Equal(TimeToLive.MaxDuration, record.Lifetime.TimeToLive?.Duration);
    }

    [Fact]
    public async Task TryRecordHandledAsync_WhenResultIsInvalid_ThrowsArgumentException()
    {
        var recordService = CreateStrictMock<IRecordService>();
        var validator = CreateRecordingValidator(recordService);
        var result = new LogoutTokenValidationResult(
            TokenValidationFailureCodes.InvalidToken,
            "invalid"
        );

        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await validator.TryRecordHandledAsync(Registration, result, CancellationToken.None)
        );
    }

    [Fact]
    public async Task TryRecordHandledAsync_WhenTwoNodesHandleOneToken_RecordsItOnce()
    {
        await using var services = CreateCoordinationServices();
        var recordService = services.GetRequiredService<IRecordService>();
        var nodeA = CreateNode(recordService);
        var nodeB = CreateNode(recordService);
        var tokenOptions = new LogoutTokenTestOptions();
        var logoutToken = await CreateLogoutTokenAsync(tokenOptions, CancellationToken.None);
        var options = new LogoutTokenValidateOptions();
        var resultA = await ValidateAsync(nodeA, logoutToken, options, CancellationToken.None);
        var resultB = await ValidateAsync(nodeB, logoutToken, options, CancellationToken.None);
        Assert.True(resultA.IsValid, resultA.FailureReason);
        Assert.True(resultB.IsValid, resultB.FailureReason);

        var recordedA = await nodeA.TryRecordHandledAsync(
            Registration,
            resultA,
            CancellationToken.None
        );
        var recordedB = await nodeB.TryRecordHandledAsync(
            Registration,
            resultB,
            CancellationToken.None
        );

        Assert.True(recordedA);
        Assert.False(recordedB);
    }

    #endregion

    #region Two Node Scaffolding

    // The in-process coordination provider, whose record service every node of the cluster shares. The nodes share one
    // process and one store, so these tests pin the replay logic, not a networked provider's behavior.
    private ServiceProvider CreateCoordinationServices()
    {
        var binding = new ProviderBinding(InProcessCoordinationBuilderExtensions.ProviderName);
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddSingleton<TimeProvider>(Time);
        serviceCollection.AddLogging();
        serviceCollection.AddMetrics();
        serviceCollection.AddCoordination(builder =>
            builder.AddInProcessProvider().UseSingleNode().Bind(binding)
        );
        return serviceCollection.BuildServiceProvider();
    }

    // One node: a validator over the shared record service, with the provider's metadata and signing keys.
    private DefaultLogoutTokenValidator CreateNode(IRecordService recordService)
    {
        var metadata = new OpenIdProviderMetadata { Issuer = Issuer };
        var mockMetadata = CreateStrictMock<IProviderMetadataResolver>();
        mockMetadata
            .Setup(x =>
                x.GetMetadataAsync(
                    Issuer,
                    OpenIdClientTransports.Host,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(metadata)
            .Verifiable();
        var mockKeySet = CreateKeySetMock();
        var mockKeyRings = CreateStrictMock<IClientKeyRingProvider>();
        var providerJwtValidator = CreateProviderJwtValidator(
            mockKeySet.Object,
            mockKeyRings.Object
        );
        return CreateValidator(mockMetadata.Object, providerJwtValidator, recordService);
    }

    #endregion
}
