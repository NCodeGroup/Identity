// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using NCode.Buffers;
using NCode.Coordination;
using NCode.Identity.OpenId.Client;
using NCode.Identity.Secrets.Persistence;
using NCode.Jose;
using NCode.Jose.Algorithms;
using NCode.Jose.Credentials;
using NCode.Jwt;
using NCode.Jwt.Issuance;
using NCode.Secrets;
using NCode.Secrets.Collections;
using NCode.Secrets.KeyMaterial;
using NCode.Secrets.Keys;
using Xunit;

namespace NCode.Identity.OpenId.GlobalDirectory.Server.Tokens;

public sealed class DirectoryTokenIssuerTests : DefaultDirectoryStoreTestBase
{
    private const string DirectoryIssuer = "https://directory.example";
    private const string TokenEndpoint = "https://directory.example/directory/v1/token";
    private const string RingName = "directory";
    private const string ClientId = "cell-cell-a";

    private ServiceProvider ServiceProvider { get; }
    private RSA DirectoryRsa { get; } = RSA.Create(2048);
    private RSA CellRsa { get; } = RSA.Create(2048);
    private RSA OtherRsa { get; } = RSA.Create(2048);
    private SecretKey DirectoryKey { get; }
    private SecretKey CellKey { get; }
    private SecretKey OtherKey { get; }
    private FakeJwksReader JwksReader { get; } = new();
    private DirectoryTokenIssuer TokenIssuer { get; }
    private IOptions<DirectoryServerOptions> ServerOptions { get; }
    private DirectoryClientAssertionValidator Validator { get; }
    private DirectoryTokenIssuer EmptyRingIssuer { get; }

    public DirectoryTokenIssuerTests()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLogging();
        serviceCollection
            .AddSecretsLibrary()
            .AddJoseLibrary()
            .AddJwtLibrary()
            .AddOpenIdClientLibrary();
        DirectoryServerTestOptions.AddSingleNodeCoordination(serviceCollection);
        ServiceProvider = serviceCollection.BuildServiceProvider();

        var factory = ServiceProvider.GetRequiredService<ISecretKeyFactory>();
        DirectoryKey = factory.CreateRsa(new KeyMetadata { KeyId = "dir" }, DirectoryRsa);
        CellKey = factory.CreateRsa(new KeyMetadata { KeyId = "cell-key" }, CellRsa);
        OtherKey = factory.CreateRsa(new KeyMetadata { KeyId = "other-key" }, OtherRsa);

        var collectionFactory = ServiceProvider.GetRequiredService<ISecretKeyCollectionFactory>();
        var ring = collectionFactory.Create([DirectoryKey]);
        var emptyRing = collectionFactory.Create([]);

        var options = ServerOptions = Microsoft.Extensions.Options.Options.Create(
            new DirectoryServerOptions
            {
                Issuer = DirectoryIssuer,
                KeyRing = RingName,
                TokenLifetime = TimeSpan.FromMinutes(5),
            }
        );

        TokenIssuer = CreateIssuer(ring, options);
        EmptyRingIssuer = CreateIssuer(emptyRing, options);
        Validator = CreateValidator();
    }

    // Each validator stands for a node of the directory; all of them share the provider's records, as a cluster's nodes
    // share its store.
    private DirectoryClientAssertionValidator CreateValidator(
        IRecordService? recordService = null,
        ILogger<DirectoryClientAssertionValidator>? logger = null
    )
    {
        recordService ??= ServiceProvider.GetRequiredService<IRecordService>();
        var hostOptions = ServiceProvider.GetRequiredService<IOptions<CoordinationHostOptions>>();
        var algorithmCollectionProvider =
            ServiceProvider.GetRequiredService<IAlgorithmCollectionProvider>();
        var jwtValidator = ServiceProvider.GetRequiredService<NCode.Jwt.Validation.IJwtValidator>();
        return new(
            System.TimeProvider.System,
            CellClientKeys,
            JwksReader,
            algorithmCollectionProvider,
            jwtValidator,
            recordService,
            hostOptions,
            ServerOptions,
            logger ?? NullLogger<DirectoryClientAssertionValidator>.Instance
        );
    }

    private sealed class MessageLogger : ILogger<DirectoryClientAssertionValidator>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        ) => Messages.Add(formatter(state, exception));
    }

    private DirectoryTokenIssuer CreateIssuer(
        ISecretKeyCollection ring,
        IOptions<DirectoryServerOptions> options
    )
    {
        var ringProvider = new Mock<IClientKeyRingProvider>(MockBehavior.Strict);
        ringProvider.Setup(provider => provider.GetKeyRing(RingName)).Returns(ring);
        return new DirectoryTokenIssuer(
            System.TimeProvider.System,
            ringProvider.Object,
            ServiceProvider.GetRequiredService<IAlgorithmCollectionProvider>(),
            ServiceProvider.GetRequiredService<ICredentialSelector>(),
            ServiceProvider.GetRequiredService<IJwtIssuer>(),
            ServiceProvider.GetRequiredService<IIssuerAccessTokenValidator>(),
            options
        );
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        await ServiceProvider.DisposeAsync();
        DirectoryRsa.Dispose();
        CellRsa.Dispose();
        OtherRsa.Dispose();
        await base.DisposeAsyncCore();
    }

    private async ValueTask RegisterCellAsync(CancellationToken cancellationToken = default)
    {
        var registration = new CellRegistration
        {
            Name = "cell-a",
            Region = "region-a",
            Kind = CellKinds.Shared,
            Jwks = JsonElement.Parse("""{"keys":[]}"""),
        };
        await CellRegistry.RegisterAsync(registration, cancellationToken);
        JwksReader.Keys = [CellKey];
    }

    private async ValueTask<string> CreateAssertionAsync(
        SecretKey? signingKey = null,
        string issuer = ClientId,
        string subject = ClientId,
        string audience = TokenEndpoint,
        TimeSpan? expiresIn = null,
        object? jti = null,
        string algorithmName = "PS256",
        CancellationToken cancellationToken = default
    )
    {
        var now = DateTimeOffset.UtcNow;
        Assert.True(
            ServiceProvider
                .GetRequiredService<IAlgorithmCollectionProvider>()
                .Collection.TryGetSignatureAlgorithm(algorithmName, out var algorithm)
        );

        var claims = new Dictionary<string, object>
        {
            ["sub"] = subject,
            ["jti"] = jti ?? Guid.NewGuid().ToString("N"),
        };
        var parameters = new JwtIssuanceParameters
        {
            SigningCredentials = new JoseSigningCredentials(signingKey ?? CellKey, algorithm),
            EnsureTokenLifetime = false,
            Issuer = issuer,
            Audiences = [audience],
            IssuedAt = now.AddMinutes(-1),
            NotBefore = now.AddMinutes(-1),
            Expires = now + (expiresIn ?? TimeSpan.FromMinutes(1)),
            ExtraPayloadClaims = claims,
        };
        return await ServiceProvider
            .GetRequiredService<IJwtIssuer>()
            .IssueAsync(parameters, cancellationToken);
    }

    private async ValueTask<DirectoryClientAssertionResult> ValidateAsync(
        string assertion,
        CancellationToken cancellationToken = default
    ) => await Validator.ValidateAsync(assertion, TokenEndpoint, cancellationToken);

    #region IssueAsync and ValidateAsync Tests

    [Fact]
    public async Task IssueAsync_ThenValidateAsync_RoundTripsTheCellsToken()
    {
        var token = await TokenIssuer.IssueAsync("cell-a", CancellationToken.None);

        var result = await TokenIssuer.ValidateAsync(token, CancellationToken.None);

        Assert.True(result.IsValid, result.FailureReason);
        var payload = result.Payload;
        Assert.Equal(DirectoryIssuer, payload.GetProperty("iss").GetString());
        Assert.Equal("urn:ncode:directory", payload.GetProperty("aud").GetString());
        Assert.Equal("directory", payload.GetProperty("scope").GetString());
        Assert.Equal(ClientId, payload.GetProperty("client_id").GetString());
        Assert.Equal(ClientId, payload.GetProperty("sub").GetString());
        Assert.False(string.IsNullOrEmpty(payload.GetProperty("jti").GetString()));
        Assert.False(payload.TryGetProperty("cnf", out _));
        var lifetime =
            payload.GetProperty("exp").GetInt64() - payload.GetProperty("iat").GetInt64();
        Assert.Equal(300, lifetime);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheTokenIsSignedByAnotherKey_IsInvalid()
    {
        var other = new DirectoryTokenIssuerSigner(ServiceProvider, OtherKey);

        var token = await other.CreateAsync(DirectoryIssuer, "urn:ncode:directory");

        var result = await TokenIssuer.ValidateAsync(token, CancellationToken.None);
        Assert.False(result.IsValid);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheAudienceIsWrong_IsInvalid()
    {
        var signer = new DirectoryTokenIssuerSigner(ServiceProvider, DirectoryKey);

        var token = await signer.CreateAsync(DirectoryIssuer, "urn:ncode:management");

        var result = await TokenIssuer.ValidateAsync(token, CancellationToken.None);
        Assert.False(result.IsValid);
        Assert.Equal(TokenValidationFailureCodes.InvalidAudience, result.FailureCode);
    }

    [Fact]
    public async Task IssueAsync_WhenTheKeyRingHasNoKey_Throws()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await EmptyRingIssuer.IssueAsync("cell-a", CancellationToken.None)
        );
    }

    #endregion

    #region DirectoryClientAssertionValidator Tests

    [Fact]
    public async Task ValidateAssertionAsync_WhenTheAssertionIsGood_NamesTheCell()
    {
        await RegisterCellAsync();
        var assertion = await CreateAssertionAsync();

        var result = await ValidateAsync(assertion);

        Assert.True(result.IsValid, result.FailureReason);
        Assert.Equal("cell-a", result.CellName);
    }

    [Fact]
    public async Task ValidateAssertionAsync_WhenTheAudienceIsTheIssuer_NamesTheCell()
    {
        await RegisterCellAsync();
        var assertion = await CreateAssertionAsync(audience: DirectoryIssuer);

        var result = await ValidateAsync(assertion);

        Assert.True(result.IsValid, result.FailureReason);
    }

    [Fact]
    public async Task ValidateAssertionAsync_WhenTheAudienceIsWrong_IsRefused()
    {
        await RegisterCellAsync();
        var assertion = await CreateAssertionAsync(audience: "https://other.example/token");

        var result = await ValidateAsync(assertion);

        Assert.False(result.IsValid);
        Assert.Equal("The assertion is invalid.", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAssertionAsync_WhenTheJtiIsReplayed_IsRefused()
    {
        await RegisterCellAsync();
        var assertion = await CreateAssertionAsync(jti: "same");
        var replay = await CreateAssertionAsync(jti: "same");
        var logger = new MessageLogger();
        var validator = CreateValidator(logger: logger);

        var first = await validator.ValidateAsync(assertion, TokenEndpoint, CancellationToken.None);
        var second = await validator.ValidateAsync(replay, TokenEndpoint, CancellationToken.None);

        Assert.True(first.IsValid, first.FailureReason);
        Assert.False(second.IsValid);
        Assert.Equal("The assertion is invalid.", second.FailureReason);
        Assert.Contains("The assertion was used before.", Assert.Single(logger.Messages));
    }

    [Fact]
    public async Task ValidateAssertionAsync_WhenTheAssertionIsGood_RecordsItsJtiUnderTheCellsDigestKey()
    {
        await RegisterCellAsync();
        var assertion = await CreateAssertionAsync(jti: "j-1");
        // The key is written out here rather than taken from the validator, so a change to it fails the test.
        var jtiBytes = SecureEncoding.UTF8.GetBytes("j-1");
        var digest = SHA256.HashData(jtiBytes);
        var encodedDigest = BinaryTextEncoding.EncodeToString(
            digest,
            BinaryTextFormat.Base64UrlStrict
        );
        var keyspace = new Keyspace(DirectoryServerTestOptions.Cluster, "directory");
        var expectedKey = keyspace.CreateKey("directory_assertion_jti", "cell-a", encodedDigest);
        var recordService = ServiceProvider.GetRequiredService<IRecordService>();
        Assert.Equal(
            "test/directory:directory_assertion_jti/cell-a/tGFBNCCecq--n7UUc5KkknZoGAun0HLs6_1RBYyqwrQ",
            expectedKey.ToString()
        );

        var result = await ValidateAsync(assertion);

        Assert.True(result.IsValid, result.FailureReason);
        var recorded = await recordService.ReadAsync(expectedKey, null, CancellationToken.None);
        Assert.NotNull(recorded);
    }

    [Fact]
    public async Task ValidateAssertionAsync_WhenAnotherNodeAcceptedTheJti_IsRefused()
    {
        await RegisterCellAsync();
        var assertion = await CreateAssertionAsync(jti: "shared");
        var logger = new MessageLogger();
        var otherNode = CreateValidator(logger: logger);

        var first = await ValidateAsync(assertion);
        var second = await otherNode.ValidateAsync(
            assertion,
            TokenEndpoint,
            CancellationToken.None
        );

        Assert.True(first.IsValid, first.FailureReason);
        Assert.False(second.IsValid);
        Assert.Equal("The assertion is invalid.", second.FailureReason);
        Assert.Contains("The assertion was used before.", Assert.Single(logger.Messages));
    }

    [Fact]
    public async Task ValidateAssertionAsync_WhenTheAssertionIsGood_KeepsItsRecordUntilExpiryAndClockSkew()
    {
        await RegisterCellAsync();
        var expiresIn = TimeSpan.FromMinutes(1);
        var assertion = await CreateAssertionAsync(expiresIn: expiresIn);
        var recordService = ServiceProvider.GetRequiredService<IRecordService>();
        TimeSpan? captured = null;
        var capturing = new Mock<IRecordService>();
        capturing
            .Setup(x =>
                x.CreateAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<RecordLifetime>(),
                    It.IsAny<OperationOptions?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                (
                    CoordinationKey key,
                    ReadOnlyMemory<byte> value,
                    RecordLifetime lifetime,
                    OperationOptions? options,
                    CancellationToken cancellationToken
                ) =>
                {
                    captured = lifetime.TimeToLive?.Duration;
                    return recordService.CreateAsync(
                        key,
                        value,
                        lifetime,
                        options,
                        cancellationToken
                    );
                }
            );
        var validator = CreateValidator(capturing.Object);

        var result = await validator.ValidateAsync(
            assertion,
            TokenEndpoint,
            CancellationToken.None
        );

        Assert.True(result.IsValid, result.FailureReason);
        Assert.NotNull(captured);
        var expected = expiresIn + DirectoryClientAssertionValidator.ClockSkew;
        var actual = captured.Value;
        Assert.InRange(actual, expected - TimeSpan.FromSeconds(10), expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData(42)]
    public async Task ValidateAssertionAsync_WhenTheJtiIsNotText_IsRefused(object jti)
    {
        await RegisterCellAsync();
        var assertion = await CreateAssertionAsync(jti: jti);

        var result = await ValidateAsync(assertion);

        Assert.False(result.IsValid);
        Assert.Equal("The assertion is invalid.", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAssertionAsync_WhenTheAlgorithmIsNotPermitted_IsRefused()
    {
        await RegisterCellAsync();
        var assertion = await CreateAssertionAsync(algorithmName: "RS256");

        var result = await ValidateAsync(assertion);

        Assert.False(result.IsValid);
        Assert.Equal("The assertion is invalid.", result.FailureReason);
    }

    [Fact]
    public async Task ValidateAssertionAsync_WhenTheAssertionIsExpired_IsRefused()
    {
        await RegisterCellAsync();
        var assertion = await CreateAssertionAsync(expiresIn: TimeSpan.FromMinutes(-10));

        var result = await ValidateAsync(assertion);

        Assert.False(result.IsValid);
    }

    [Fact]
    public async Task ValidateAssertionAsync_WhenTheExpiryIsTooFarAhead_IsRefused()
    {
        await RegisterCellAsync();
        var assertion = await CreateAssertionAsync(expiresIn: TimeSpan.FromMinutes(10));

        var result = await ValidateAsync(assertion);

        Assert.False(result.IsValid);
    }

    [Fact]
    public async Task ValidateAssertionAsync_WhenTheCellIsUnknown_IsRefused()
    {
        JwksReader.Keys = [CellKey];
        var assertion = await CreateAssertionAsync();

        var result = await ValidateAsync(assertion);

        Assert.False(result.IsValid);
    }

    [Fact]
    public async Task ValidateAssertionAsync_WhenTheCellIsRetired_IsRefused()
    {
        await RegisterCellAsync();
        await CellRegistry.RetireAsync("cell-a", CancellationToken.None);
        var assertion = await CreateAssertionAsync();

        var result = await ValidateAsync(assertion);

        Assert.False(result.IsValid);
    }

    [Fact]
    public async Task ValidateAssertionAsync_WhenAnotherKeySigns_IsRefused()
    {
        await RegisterCellAsync();
        var assertion = await CreateAssertionAsync(signingKey: OtherKey);

        var result = await ValidateAsync(assertion);

        Assert.False(result.IsValid);
    }

    [Fact]
    public async Task ValidateAssertionAsync_WhenTheSubjectIsNotTheIssuer_IsRefused()
    {
        await RegisterCellAsync();
        var assertion = await CreateAssertionAsync(subject: "cell-cell-b");

        var result = await ValidateAsync(assertion);

        Assert.False(result.IsValid);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-jwt")]
    [InlineData("a.b.c")]
    public async Task ValidateAssertionAsync_WhenTheAssertionIsMalformed_IsRefused(string assertion)
    {
        await RegisterCellAsync();

        var result = await ValidateAsync(assertion);

        Assert.False(result.IsValid);
    }

    [Fact]
    public async Task ValidateAssertionAsync_WhenTheIssuerIsNotACellClient_IsRefused()
    {
        await RegisterCellAsync();
        var assertion = await CreateAssertionAsync(issuer: "other-a", subject: "other-a");

        var result = await ValidateAsync(assertion);

        Assert.False(result.IsValid);
    }

    #endregion

    private sealed class DirectoryTokenIssuerSigner(IServiceProvider serviceProvider, SecretKey key)
    {
        public async ValueTask<string> CreateAsync(
            string issuer,
            string audience,
            CancellationToken cancellationToken = default
        )
        {
            Assert.True(
                serviceProvider
                    .GetRequiredService<IAlgorithmCollectionProvider>()
                    .Collection.TryGetSignatureAlgorithm("PS256", out var algorithm)
            );
            var now = DateTimeOffset.UtcNow;
            var parameters = new JwtIssuanceParameters
            {
                SigningCredentials = new JoseSigningCredentials(key, algorithm),
                TokenType = JoseTokenTypes.AccessTokenJwt,
                EnsureTokenLifetime = false,
                Issuer = issuer,
                Audiences = [audience],
                IssuedAt = now,
                Expires = now.AddMinutes(2),
            };
            return await serviceProvider
                .GetRequiredService<IJwtIssuer>()
                .IssueAsync(parameters, cancellationToken);
        }
    }

    private sealed class FakeJwksReader : IPublicJwksReader
    {
        public IReadOnlyList<SecretKey> Keys { get; set; } = [];

        public bool TryRead(
            JsonElement jwks,
            [NotNullWhen(true)] out IReadOnlyList<SecretKey>? keys,
            [NotNullWhen(false)] out string? error
        )
        {
            keys = Keys;
            error = null;
            return true;
        }
    }
}
