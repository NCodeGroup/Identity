// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Buffers;
using NCode.Coordination;
using NCode.Identity.OpenId.Client;
using NCode.Identity.OpenId.GlobalDirectory.ControlPlane;
using NCode.Jose.DPoP;
using NCode.Jwk;
using NCode.Secrets.Collections;
using NCode.Secrets.Keys;
using Xunit;

namespace NCode.Identity.OpenId.GlobalDirectory.Tests;

public class ReplicatedManagementTokenValidatorTests : BaseTests
{
    private const string Issuer = "https://control-plane.example.test";
    private const string ManagementUrl = "https://cell-a.example.test/ignored";
    private const string CellName = "cell-a";
    private const string Audience = "urn:ncode:management";
    private const string AccessToken = "access-token";
    private const string ProofJwt = "header.payload.signature";
    private const string Thumbprint = "thumbprint";
    private const string Jti = "jti-1";
    private const string ExpectedHttpUri = "https://cell-a.example.test/base/api/tenants";

    private static DateTimeOffset IssuedAt { get; } = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static TimeSpan Lifetime { get; } = TimeSpan.FromSeconds(60);
    private static TimeToLive ProofTimeToLive { get; } = new(Lifetime);
    private static Revision Revision { get; } = new(1);
    private static CoordinationHostOptions HostOptionsValue { get; } = new() { Cluster = "test" };

    // The proofs are made now, so the replay record lives for the whole lifetime.
    private FakeTimeProvider Time { get; } = new(IssuedAt);

    private Mock<IIssuerAccessTokenValidator> AccessTokenValidatorMock { get; }
    private Mock<IControlPlaneReplica> ReplicaMock { get; }
    private Mock<ISecretKeyCollectionFactory> KeyCollectionFactoryMock { get; }
    private Mock<ISecretKeyCollection> SigningKeysMock { get; }
    private Mock<IDPoPProofService> ProofServiceMock { get; }
    private Mock<IRecordService> ReplayKeysMock { get; }

    // How often a test calls the replica, the access-token validator and the proof service.
    private Func<Times> ExpectedCalls { get; set; } = Times.Once;

    public ReplicatedManagementTokenValidatorTests()
    {
        AccessTokenValidatorMock = CreateStrictMock<IIssuerAccessTokenValidator>();
        ReplicaMock = CreateStrictMock<IControlPlaneReplica>();
        KeyCollectionFactoryMock = CreateStrictMock<ISecretKeyCollectionFactory>();
        SigningKeysMock = CreateStrictMock<ISecretKeyCollection>();
        ProofServiceMock = CreateStrictMock<IDPoPProofService>();
        ReplayKeysMock = CreateStrictMock<IRecordService>();
    }

    #region Scaffolding

    private ReplicatedManagementTokenValidator CreateValidator(
        string issuer = Issuer,
        string managementUrl = ManagementUrl,
        IRecordService? recordService = null
    )
    {
        var cellOptionsValue = new CellOptions
        {
            Name = CellName,
            ManagementUrl = managementUrl,
            ControlPlane = new ControlPlaneOptions { Issuer = issuer },
        };
        var hostOptions = Options.Create(HostOptionsValue);
        var cellOptions = Options.Create(cellOptionsValue);

        return new ReplicatedManagementTokenValidator(
            AccessTokenValidatorMock.Object,
            ReplicaMock.Object,
            KeyCollectionFactoryMock.Object,
            ProofServiceMock.Object,
            recordService ?? ReplayKeysMock.Object,
            hostOptions,
            cellOptions,
            Time
        );
    }

    private ServiceProvider CreateCoordination()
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

    // The key is written out here rather than taken from the validator, so a change to it fails the test.
    private static CoordinationKey ReplayKeyFor(string jti)
    {
        var material = $"{Thumbprint.Length}:{Thumbprint}{jti}";
        var materialBytes = SecureEncoding.UTF8.GetBytes(material);
        var digest = SHA256.HashData(materialBytes);
        var encodedDigest = BinaryTextEncoding.EncodeToString(
            digest,
            BinaryTextFormat.Base64UrlStrict
        );
        var keyspace = new Keyspace("test", "control-plane");
        var key = keyspace.CreateKey("management_dpop_jti", CellName, encodedDigest);
        if (jti == Jti)
            Assert.Equal(
                "test/control-plane:management_dpop_jti/cell-a/VRSfsc_BnN8E1xl4fA2ja6bdEAsMeCEmSB2JcLBToOw",
                key.ToString()
            );
        return key;
    }

    private static DefaultHttpContext CreateHttpContext(
        string? authorization,
        params string[] proofs
    )
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Method = "POST";
        httpContext.Request.Host = new HostString("evil.example.test");
        httpContext.Request.PathBase = "/base";
        httpContext.Request.Path = "/api/tenants";
        if (authorization is not null)
            httpContext.Request.Headers.Authorization = authorization;
        if (proofs.Length > 0)
            httpContext.Request.Headers["DPoP"] = proofs;
        return httpContext;
    }

    private static IssuerAccessTokenResult CreateValid(string payloadJson) =>
        new(JsonElement.Parse(payloadJson), Issuer);

    private static string CreateBoundPayload(string thumbprint = Thumbprint) =>
        $$$"""{"sub":"user-1","client_id":"client-1","scope":"a b","cnf":{"jkt":"{{{thumbprint}}}"}}""";

    private static DPoPProof CreateProof(string thumbprint = Thumbprint, string jti = Jti) =>
        new()
        {
            Algorithm = "ES256",
            PublicKey = new JsonWebKey(
                JsonElement.Parse("""{"kty":"EC","crv":"P-256","x":"x","y":"y"}""")
            ),
            JwkThumbprint = thumbprint,
            Jti = jti,
            IssuedAt = IssuedAt,
        };

    private void SetupReplica(bool hasKeys = true, params string[] revokedKeyIds)
    {
        var keys = new ReplicatedManagementKeys
        {
            HasKeys = hasKeys,
            Keys = [],
            RevokedKeyIds = new HashSet<string>(revokedKeyIds, StringComparer.Ordinal),
        };

        ReplicaMock
            .Setup(x => x.GetManagementKeysAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(keys)
            .Verifiable(ExpectedCalls);
    }

    private void SetupAccessTokenValidator(string token, IssuerAccessTokenResult result)
    {
        KeyCollectionFactoryMock
            .Setup(x => x.Create(It.IsAny<IEnumerable<SecretKey>>()))
            .Returns(SigningKeysMock.Object)
            .Verifiable(ExpectedCalls);

        AccessTokenValidatorMock
            .Setup(x =>
                x.ValidateAsync(
                    It.Is<IssuerAccessTokenValidationRequest>(request =>
                        request.Issuer == Issuer
                        && request.Audience == Audience
                        && request.Token == token
                        && ReferenceEquals(request.SigningKeys, SigningKeysMock.Object)
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(result)
            .Verifiable(ExpectedCalls);
    }

    private void SetupAccessTokenValidator(IssuerAccessTokenResult result) =>
        SetupAccessTokenValidator(AccessToken, result);

    private static string CreateTokenWithKeyId(string keyId)
    {
        var header = BinaryTextEncoding.EncodeToString(
            SecureEncoding.UTF8.GetBytes($$"""{"alg":"ES256","kid":"{{keyId}}"}"""),
            BinaryTextFormat.Base64UrlStrict
        );
        return $"{header}.payload.signature";
    }

    private void SetupProofService(DPoPProof? proof, string? error = null) =>
        ProofServiceMock
            .Setup(x =>
                x.ValidateProof(
                    ProofJwt,
                    It.Is<DPoPProofValidationParameters>(p =>
                        p.HttpMethod == "POST"
                        && p.HttpUri == ExpectedHttpUri
                        && p.AccessToken == AccessToken
                        && p.Lifetime == Lifetime
                        && p.AllowedAlgorithms.SequenceEqual(
                            new[] { "ES256", "ES384", "ES512", "PS256", "PS384", "PS512", "EdDSA" }
                        )
                    )
                )
            )
            .Returns(
                proof is null
                    ? DPoPProofValidationResult.Fail(
                        DPoPValidationFailureCodes.InvalidProof,
                        error ?? "The proof is invalid."
                    )
                    : DPoPProofValidationResult.Success(proof)
            )
            .Verifiable(ExpectedCalls);

    private void SetupReplayKeys(bool added, string jti = Jti)
    {
        var expectedKey = ReplayKeyFor(jti);
        var result = added ? RecordWriteResult.Written(Revision) : RecordWriteResult.Conflict;

        ReplayKeysMock
            .Setup(x =>
                x.CreateAsync(
                    expectedKey,
                    It.Is<ReadOnlyMemory<byte>>(value => value.IsEmpty),
                    It.Is<RecordLifetime>(lifetime => lifetime.TimeToLive == ProofTimeToLive),
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(result)
            .Verifiable(Times.Once);
    }

    #endregion

    #region ValidateAsync Tests

    [Fact]
    public async Task ValidateAsync_WhenReplicaHoldsNoKeys_ReturnsUnavailableWithRetryAfter()
    {
        SetupReplica(hasKeys: false);

        var validation = await CreateValidator()
            .ValidateAsync(
                CreateHttpContext($"DPoP {AccessToken}", ProofJwt),
                CancellationToken.None
            );

        Assert.False(validation.IsAuthenticated);
        Assert.True(validation.IsUnavailable);
        Assert.Equal(
            TimeSpan.FromSeconds(GlobalDirectoryProtocol.UnavailableRetryAfterSeconds),
            validation.RetryAfter
        );
    }

    [Fact]
    public async Task ValidateAsync_WithBearerScheme_ReturnsUnauthenticated()
    {
        var validation = await CreateValidator()
            .ValidateAsync(
                CreateHttpContext($"Bearer {AccessToken}", ProofJwt),
                CancellationToken.None
            );

        Assert.False(validation.IsAuthenticated);
        Assert.False(validation.IsUnavailable);
    }

    [Fact]
    public async Task ValidateAsync_WithUnboundToken_ReturnsUnauthenticated()
    {
        SetupReplica();
        SetupAccessTokenValidator(
            CreateValid("""{"sub":"user-1","client_id":"client-1","scope":"a b"}""")
        );

        var validation = await CreateValidator()
            .ValidateAsync(
                CreateHttpContext($"DPoP {AccessToken}", ProofJwt),
                CancellationToken.None
            );

        Assert.False(validation.IsAuthenticated);
        Assert.False(validation.IsUnavailable);
    }

    [Fact]
    public async Task ValidateAsync_WithRevokedKeyId_ReturnsUnauthenticated()
    {
        SetupReplica(true, "kid-1");
        var token = CreateTokenWithKeyId("kid-1");

        var validation = await CreateValidator()
            .ValidateAsync(CreateHttpContext($"DPoP {token}", ProofJwt), CancellationToken.None);

        Assert.False(validation.IsAuthenticated);
        Assert.False(validation.IsUnavailable);
    }

    [Fact]
    public async Task ValidateAsync_WithOnlyClientId_ReturnsAuthenticatedPrincipalWithoutSubject()
    {
        SetupReplica();
        SetupAccessTokenValidator(
            CreateValid($$$"""{"client_id":"client-1","cnf":{"jkt":"{{{Thumbprint}}}"}}""")
        );
        SetupProofService(CreateProof());
        SetupReplayKeys(added: true);

        var validation = await CreateValidator()
            .ValidateAsync(
                CreateHttpContext($"DPoP {AccessToken}", ProofJwt),
                CancellationToken.None
            );

        Assert.True(validation.IsAuthenticated);
        var identity = Assert.IsType<ClaimsIdentity>(validation.Principal?.Identity);
        Assert.Null(identity.FindFirst("sub"));
        Assert.Equal("client-1", identity.FindFirst("client_id")?.Value);
    }

    [Fact]
    public async Task ValidateAsync_WithoutSubjectAndClientId_ReturnsUnauthenticated()
    {
        SetupReplica();
        SetupAccessTokenValidator(
            CreateValid($$$"""{"scope":"a","cnf":{"jkt":"{{{Thumbprint}}}"}}""")
        );
        SetupProofService(CreateProof());
        SetupReplayKeys(added: true);

        var validation = await CreateValidator()
            .ValidateAsync(
                CreateHttpContext($"DPoP {AccessToken}", ProofJwt),
                CancellationToken.None
            );

        Assert.False(validation.IsAuthenticated);
        Assert.False(validation.IsUnavailable);
    }

    [Fact]
    public async Task ValidateAsync_WithUnknownKeyOrWrongAudience_ReturnsUnauthenticated()
    {
        SetupReplica();
        SetupAccessTokenValidator(
            new IssuerAccessTokenResult("invalid_signature", "The key is unknown.")
        );

        var validation = await CreateValidator()
            .ValidateAsync(
                CreateHttpContext($"DPoP {AccessToken}", ProofJwt),
                CancellationToken.None
            );

        Assert.False(validation.IsAuthenticated);
        Assert.False(validation.IsUnavailable);
    }

    [Fact]
    public async Task ValidateAsync_WithoutAuthorizationHeader_ReturnsUnauthenticated()
    {
        var validation = await CreateValidator()
            .ValidateAsync(CreateHttpContext(null), CancellationToken.None);

        Assert.False(validation.IsAuthenticated);
        Assert.False(validation.IsUnavailable);
    }

    [Fact]
    public async Task ValidateAsync_WithEmptyIssuer_ReturnsUnauthenticated()
    {
        var validation = await CreateValidator(issuer: "")
            .ValidateAsync(
                CreateHttpContext($"DPoP {AccessToken}", ProofJwt),
                CancellationToken.None
            );

        Assert.False(validation.IsAuthenticated);
        Assert.False(validation.IsUnavailable);
    }

    [Fact]
    public async Task ValidateAsync_WithBoundTokenAndNoProof_ReturnsUnauthenticated()
    {
        SetupReplica();
        SetupAccessTokenValidator(CreateValid(CreateBoundPayload()));

        var validation = await CreateValidator()
            .ValidateAsync(CreateHttpContext($"DPoP {AccessToken}"), CancellationToken.None);

        Assert.False(validation.IsAuthenticated);
    }

    [Fact]
    public async Task ValidateAsync_WithBoundTokenAndTwoProofs_ReturnsUnauthenticated()
    {
        SetupReplica();
        SetupAccessTokenValidator(CreateValid(CreateBoundPayload()));

        var validation = await CreateValidator()
            .ValidateAsync(
                CreateHttpContext($"DPoP {AccessToken}", ProofJwt, ProofJwt),
                CancellationToken.None
            );

        Assert.False(validation.IsAuthenticated);
    }

    [Fact]
    public async Task ValidateAsync_WithBoundTokenAndNoManagementUrl_ReturnsUnauthenticated()
    {
        SetupReplica();
        SetupAccessTokenValidator(CreateValid(CreateBoundPayload()));

        var validation = await CreateValidator(managementUrl: "")
            .ValidateAsync(
                CreateHttpContext($"DPoP {AccessToken}", ProofJwt),
                CancellationToken.None
            );

        Assert.False(validation.IsAuthenticated);
    }

    [Fact]
    public async Task ValidateAsync_WithBoundTokenAndManagementUrlWithSurroundingWhitespace_ReturnsUnauthenticated()
    {
        SetupReplica();
        SetupAccessTokenValidator(CreateValid(CreateBoundPayload()));

        var validation = await CreateValidator(
                managementUrl: " https://cell-a.example.test/ignored"
            )
            .ValidateAsync(
                CreateHttpContext($"DPoP {AccessToken}", ProofJwt),
                CancellationToken.None
            );

        Assert.False(validation.IsAuthenticated);
    }

    [Fact]
    public async Task ValidateAsync_WithProofTheServiceRejects_ReturnsUnauthenticated()
    {
        SetupReplica();
        SetupAccessTokenValidator(CreateValid(CreateBoundPayload()));
        SetupProofService(null, "The proof is invalid.");

        var validation = await CreateValidator()
            .ValidateAsync(
                CreateHttpContext($"DPoP {AccessToken}", ProofJwt),
                CancellationToken.None
            );

        Assert.False(validation.IsAuthenticated);
    }

    [Fact]
    public async Task ValidateAsync_WithProofMadeWithAnotherKey_ReturnsUnauthenticated()
    {
        SetupReplica();
        SetupAccessTokenValidator(CreateValid(CreateBoundPayload()));
        SetupProofService(CreateProof("other-thumbprint"));

        var validation = await CreateValidator()
            .ValidateAsync(
                CreateHttpContext($"DPoP {AccessToken}", ProofJwt),
                CancellationToken.None
            );

        Assert.False(validation.IsAuthenticated);
    }

    [Fact]
    public async Task ValidateAsync_WithReplayedProof_ReturnsUnauthenticated()
    {
        SetupReplica();
        SetupAccessTokenValidator(CreateValid(CreateBoundPayload()));
        SetupProofService(CreateProof());
        SetupReplayKeys(added: false);

        var validation = await CreateValidator()
            .ValidateAsync(
                CreateHttpContext($"DPoP {AccessToken}", ProofJwt),
                CancellationToken.None
            );

        Assert.False(validation.IsAuthenticated);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheProofsWindowHasPassed_ReturnsUnauthenticatedWithoutARecord()
    {
        var payload = CreateBoundPayload();
        var accessToken = CreateValid(payload);
        var proof = CreateProof();
        SetupReplica();
        SetupAccessTokenValidator(accessToken);
        SetupProofService(proof);
        Time.Advance(Lifetime);
        var httpContext = CreateHttpContext($"DPoP {AccessToken}", ProofJwt);

        // A strict mock without a record setup, so a record would fail the test.
        var validation = await CreateValidator().ValidateAsync(httpContext, CancellationToken.None);

        Assert.False(validation.IsAuthenticated);
        Assert.Empty(ReplayKeysMock.Invocations);
    }

    [Fact]
    public async Task ValidateAsync_WhenAnotherNodeAcceptedTheProof_ReturnsUnauthenticated()
    {
        // Each node calls the replica, the access-token validator and the proof service once.
        ExpectedCalls = () => Times.Exactly(2);
        SetupReplica();
        var payload = CreateBoundPayload();
        var validToken = CreateValid(payload);
        SetupAccessTokenValidator(validToken);
        var proof = CreateProof();
        SetupProofService(proof);
        await using var coordination = CreateCoordination();
        var recordService = coordination.GetRequiredService<IRecordService>();
        var nodeA = CreateValidator(recordService: recordService);
        var nodeB = CreateValidator(recordService: recordService);

        var contextA = CreateHttpContext($"DPoP {AccessToken}", ProofJwt);
        var first = await nodeA.ValidateAsync(contextA, CancellationToken.None);
        var contextB = CreateHttpContext($"DPoP {AccessToken}", ProofJwt);
        var second = await nodeB.ValidateAsync(contextB, CancellationToken.None);

        Assert.True(first.IsAuthenticated);
        Assert.False(second.IsAuthenticated);
    }

    [Fact]
    public async Task ValidateAsync_WithBoundTokenAndValidProof_ReturnsAuthenticatedPrincipal()
    {
        SetupReplica();
        SetupAccessTokenValidator(CreateValid(CreateBoundPayload()));
        SetupProofService(CreateProof());
        SetupReplayKeys(added: true);

        var validation = await CreateValidator()
            .ValidateAsync(
                CreateHttpContext($"DPoP {AccessToken}", ProofJwt),
                CancellationToken.None
            );

        Assert.True(validation.IsAuthenticated);
        var identity = Assert.IsType<ClaimsIdentity>(validation.Principal?.Identity);
        Assert.Equal("user-1", identity.FindFirst("sub")?.Value);
        Assert.Equal("client-1", identity.FindFirst("client_id")?.Value);
        Assert.Equal("a b", Assert.Single(identity.FindAll("scope")).Value);
    }

    [Fact]
    public async Task ValidateAsync_WhenTheProofsJtiIsLong_RecordsAKeyOfBoundedLength()
    {
        SetupReplica();
        SetupAccessTokenValidator(CreateValid(CreateBoundPayload()));
        var longJti = new string('j', 4_000);
        var proof = CreateProof(jti: longJti);
        SetupProofService(proof);
        SetupReplayKeys(added: true, longJti);

        var validation = await CreateValidator()
            .ValidateAsync(
                CreateHttpContext($"DPoP {AccessToken}", ProofJwt),
                CancellationToken.None
            );

        Assert.True(validation.IsAuthenticated);
    }

    #endregion
}
