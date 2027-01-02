// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NCode.Buffers;
using NCode.Identity.Cryptography;
using NCode.Identity.Events.Audit;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Management.Auditing;
using NCode.Identity.OpenId.Management.Authorization;
using NCode.Identity.OpenId.Management.Contracts.Connections;
using NCode.Identity.OpenId.Management.Contracts.Secrets;
using NCode.Identity.OpenId.Management.Endpoints.Secrets;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Secrets.Persistence;
using NCode.Identity.Secrets.Persistence.DataContracts;
using NCode.Identity.Secrets.Persistence.Protection;
using NCode.Secrets;
using NCode.Secrets.KeyMaterial;
using NCode.Secrets.Keys;
using NCode.Secrets.KeyTypes;

namespace NCode.Identity.OpenId.Management.Endpoints.Connections;

public sealed class ConnectionSecretApiEndpointHandlerTests : IDisposable
{
    private const string TenantId = "tenant-1";
    private const string ConnectionId = "connection-1";
    private const string StrategyName = "upstream";
    private const string SecretId = "secret-1";
    private const string NewSecretId = "secret-new";
    private const string Value = "the-value-the-provider-issued";
    private const string ValidatorDetail = "The validator refuses it.";
    private const string NoCredentialDetail =
        "The connection's strategy presents no credential or is not registered.";
    private const string NoValueDetail =
        "The request must supply the value of the shared secret that the provider issued.";
    private const string KeyPairNamesItsUseDetail =
        "A connection's key pair must name its use and its algorithm.";
    private const string IdentifierTakenDetail =
        "A secret with the specified identifier already exists.";
    private const string ForbiddenDetail = "The caller is not authorized for this operation.";
    private const string NotFoundDetail = "The resource does not exist.";
    private const string StaleDetail =
        "The supplied If-Match entity tag does not match the current secret.";

    private static DateTimeOffset Now { get; } = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    private MockRepository MockRepository { get; } = new(MockBehavior.Strict);
    private Mock<IStoreManagerFactory> MockStoreManagerFactory { get; }
    private Mock<IStoreManager> MockStoreManager { get; }
    private Mock<IConnectionStore> MockStore { get; }
    private Mock<IAuthorizationService> MockAuthorizationService { get; }
    private Mock<IConnectionStrategyCatalog> MockStrategyCatalog { get; }
    private Mock<ISecretValidator> MockSecretValidator { get; }
    private Mock<ISecretKeyTypeCatalog> MockKeyTypeCatalog { get; }
    private Mock<ISecretGenerator> MockSecretGenerator { get; }
    private Mock<ISecretSerializer> MockSecretSerializer { get; }
    private Mock<ISecretPublicKeyConverter> MockPublicKeyConverter { get; }
    private Mock<ISecretProtectorProvider> MockProtectorProvider { get; }
    private Mock<ISecretProtector> MockProtector { get; }
    private Mock<ICryptoService> MockCryptoService { get; }
    private Mock<IManagementAuditRecorder> MockAuditRecorder { get; }
    private List<(string SecretId, string ChangeType, JsonElement? Values)> Audited { get; } = [];
    private ConnectionSecretApiEndpointHandler Handler { get; }

    public ConnectionSecretApiEndpointHandlerTests()
    {
        MockStoreManagerFactory = MockRepository.Create<IStoreManagerFactory>();
        MockStoreManager = MockRepository.Create<IStoreManager>();
        MockStore = MockRepository.Create<IConnectionStore>();
        MockAuthorizationService = MockRepository.Create<IAuthorizationService>();
        MockStrategyCatalog = MockRepository.Create<IConnectionStrategyCatalog>();
        MockSecretValidator = MockRepository.Create<ISecretValidator>();
        MockKeyTypeCatalog = MockRepository.Create<ISecretKeyTypeCatalog>();
        MockSecretGenerator = MockRepository.Create<ISecretGenerator>();
        MockSecretSerializer = MockRepository.Create<ISecretSerializer>();
        MockPublicKeyConverter = MockRepository.Create<ISecretPublicKeyConverter>();
        MockProtectorProvider = MockRepository.Create<ISecretProtectorProvider>();
        MockProtector = MockRepository.Create<ISecretProtector>();
        MockCryptoService = MockRepository.Create<ICryptoService>();
        MockAuditRecorder = MockRepository.Create<IManagementAuditRecorder>();
        Handler = new ConnectionSecretApiEndpointHandler(
            MockStoreManagerFactory.Object,
            MockAuthorizationService.Object,
            MockStrategyCatalog.Object,
            MockSecretValidator.Object,
            MockKeyTypeCatalog.Object,
            MockSecretGenerator.Object,
            MockSecretSerializer.Object,
            MockPublicKeyConverter.Object,
            MockProtectorProvider.Object,
            new FakeTimeProvider(Now),
            MockCryptoService.Object,
            MockAuditRecorder.Object,
            NullLogger<ConnectionSecretApiEndpointHandler>.Instance
        );
    }

    public void Dispose() => MockRepository.Verify();

    #region Helpers

    private static DefaultHttpContext CreateHttpContext() =>
        new() { User = new ClaimsPrincipal(new ClaimsIdentity(authenticationType: "test")) };

    private void SetupAuthorization(params IAuthorizationRequirement[] operations)
    {
        foreach (var operation in operations)
        {
            SetupAuthorization(operation, AuthorizationResult.Success());
        }
    }

    // Every route authorizes at the tenant's node, never at the connection's.
    private void SetupAuthorization(
        IAuthorizationRequirement operation,
        AuthorizationResult result
    ) =>
        MockAuthorizationService
            .Setup(x =>
                x.AuthorizeAsync(
                    It.IsAny<ClaimsPrincipal>(),
                    It.Is<object?>(resource =>
                        resource is TenantScopeResource
                        && ((TenantScopeResource)resource).TenantId == TenantId
                    ),
                    It.Is<IEnumerable<IAuthorizationRequirement>>(requirements =>
                        requirements.Contains(operation)
                    )
                )
            )
            .ReturnsAsync(result)
            .Verifiable();

    private void SetupStore()
    {
        MockStoreManagerFactory
            .Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(MockStoreManager.Object)
            .Verifiable();
        MockStoreManager
            .Setup(x => x.GetStore<IConnectionStore>())
            .Returns(MockStore.Object)
            .Verifiable();
        MockStoreManager.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask).Verifiable();
    }

    private void SetupConnection(PersistedConnection? connection)
    {
        SetupStore();
        MockStore
            .Setup(x => x.GetOrDefaultAsync(ConnectionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(connection)
            .Verifiable();
    }

    private void SetupStrategy(params string[] credentialOptions)
    {
        var mockStrategy = MockRepository.Create<IConnectionStrategy>();
        mockStrategy.Setup(x => x.CredentialOptions).Returns(credentialOptions).Verifiable();
        var strategy = mockStrategy.Object;
        MockStrategyCatalog
            .Setup(x => x.TryGetStrategy(StrategyName, out strategy))
            .Returns(true)
            .Verifiable();
    }

    private void SetupUnregisteredStrategy()
    {
        IConnectionStrategy? strategy = null;
        MockStrategyCatalog
            .Setup(x => x.TryGetStrategy(StrategyName, out strategy))
            .Returns(false)
            .Verifiable();
    }

    private void SetupMint(string secretId = NewSecretId) =>
        MockCryptoService
            .Setup(x => x.GenerateKey(16, BinaryTextFormat.Base64UrlStrict))
            .Returns(secretId)
            .Verifiable();

    private void SetupProtector() =>
        MockProtectorProvider
            .Setup(x =>
                x.GetProtectorAsync(
                    SecretOwner.ForTenant(TenantId),
                    It.Is<IReadOnlyCollection<string>>(values => values.Count == 0),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(MockProtector.Object)
            .Verifiable();

    private void SetupValidateShared(DateTimeOffset expiresWhen, ManagementError? error = null) =>
        MockSecretValidator
            .Setup(x => x.ValidateSharedSecret(It.IsAny<Secret<char>>(), Now, expiresWhen))
            .Returns(error)
            .Verifiable();

    // An expression tree cannot hold the span that a secret reveals.
    private static bool IsTheValue(Secret<char> value) => value.Reveal().SequenceEqual(Value);

    private void SetupImport(DateTimeOffset expiresWhen) =>
        MockSecretGenerator
            .Setup(x =>
                x.ImportReversibleSharedSecret(
                    MockProtector.Object,
                    It.Is<SharedSecretRequest>(request =>
                        request.SecretId == NewSecretId
                        && request.CreatedWhen == Now
                        && request.ExpiresWhen == expiresWhen
                        && request.Use == null
                        && request.Algorithm == null
                    ),
                    It.Is<Secret<char>>(value => IsTheValue(value))
                )
            )
            .Returns(CreateShared(NewSecretId, expiresWhen))
            .Verifiable();

    private void SetupValidateCreate() =>
        MockSecretValidator
            .Setup(x => x.ValidateCreate(It.IsAny<CreateSecretRequest>(), Now))
            .Returns(
                (CreateSecretRequest request, DateTimeOffset _) =>
                    SecretCreateValidation.Valid(
                        new SecretKeyGenerationParameters
                        {
                            KeySizeBits = request.KeySizeBits,
                            Curve = request.Curve,
                        }
                    )
            )
            .Verifiable();

    private void SetupKeyType(string secretType, bool isAsymmetric)
    {
        var mockDescriptor = MockRepository.Create<ISecretKeyTypeDescriptor>();
        mockDescriptor.Setup(x => x.IsAsymmetric).Returns(isAsymmetric).Verifiable();
        if (isAsymmetric)
        {
            mockDescriptor.Setup(x => x.SupportsPublicKeyExport).Returns(true).Verifiable();
        }
        var descriptor = mockDescriptor.Object;
        MockKeyTypeCatalog
            .Setup(x => x.TryGet(secretType, out descriptor))
            .Returns(true)
            .Verifiable();
    }

    private void SetupAdd() =>
        MockStore
            .Setup(x =>
                x.AddSecretAsync(
                    ConnectionId,
                    It.Is<PersistedSecret>(secret => secret.SecretId == NewSecretId),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

    private void SetupSave() =>
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

    private void SetupAudit() =>
        MockAuditRecorder
            .Setup(x =>
                x.RecordConnectionSecretChangedAsync(
                    It.IsAny<HttpContext>(),
                    TenantId,
                    ConnectionId,
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<JsonElement?>()
                )
            )
            .Callback(
                (
                    HttpContext _,
                    string _,
                    string _,
                    string secretId,
                    string changeType,
                    JsonElement? values
                ) => Audited.Add((secretId, changeType, values))
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

    private static PersistedSecret CreateShared(
        string secretId = SecretId,
        DateTimeOffset? expiresWhen = null
    ) =>
        new PersistedSecretBuilder
        {
            SecretId = secretId,
            ConcurrencyToken = $"token-of-{secretId}",
            CreatedWhen = Now.AddDays(-1),
            ActivatesWhen = Now.AddDays(-1),
            RetiresWhen = expiresWhen ?? Now.AddDays(30),
            ExpiresWhen = expiresWhen ?? Now.AddDays(30),
            Origin = SecretOrigins.Supplied,
            EncodedValue = $"envelope-of-{secretId}",
        }.Build();

    private static SecretMetadataProjection CreateSharedProjection() =>
        new PersistedSecretBuilder
        {
            SecretId = SecretId,
            ConcurrencyToken = $"token-of-{SecretId}",
        }.BuildMetadataProjection();

    private static PersistedSecret CreateKeyPair(string secretId = SecretId) =>
        new PersistedSecretBuilder
        {
            SecretId = secretId,
            ConcurrencyToken = $"token-of-{secretId}",
            Use = SecretKeyUses.Signature,
            Algorithm = "ES256",
            CreatedWhen = Now.AddDays(-1),
            ActivatesWhen = Now.AddDays(-1),
            RetiresWhen = Now.AddDays(30),
            ExpiresWhen = Now.AddDays(30),
            SecretType = "ecc",
            SecretEncoding = SecretEncodings.Pkcs8,
            KeySizeBits = 256,
            EncodedValue = $"envelope-of-{secretId}",
            PublicKey = "public-key",
        }.Build();

    private static PersistedConnection CreateConnection(params PersistedSecret[] secrets) =>
        new PersistedConnectionBuilder
        {
            TenantId = TenantId,
            ConnectionId = ConnectionId,
            Name = "corp",
            Strategy = StrategyName,
            Secrets = secrets,
        }.Build();

    private static CreateSecretRequest CreateKeyPairRequest(
        string secretType = "ecc",
        string? use = SecretKeyUses.Signature,
        string? algorithm = "ES256",
        bool automaticRollover = false
    ) =>
        new()
        {
            SecretType = secretType,
            KeySizeBits = 256,
            Use = use,
            Algorithm = algorithm,
            ExpiresWhen = Now.AddDays(90),
            AutomaticRollover = automaticRollover,
        };

    private static void AssertProblem(int statusCode, string detail, IResult result)
    {
        var problem = Assert.IsType<ProblemHttpResult>(result);
        Assert.Equal(statusCode, problem.StatusCode);
        Assert.Equal(detail, problem.ProblemDetails.Detail);
    }

    private static ManagementError Error(int statusCode) =>
        new() { StatusCode = statusCode, Detail = ValidatorDetail };

    #endregion

    #region GetSecretsAsync Tests

    [Fact]
    public async Task GetSecretsAsync_WhenUnauthorized_ReturnsForbidden()
    {
        SetupAuthorization(Operations.Read, AuthorizationResult.Failed());

        var result = await Handler.GetSecretsAsync(
            CreateHttpContext(),
            TenantId,
            ConnectionId,
            CancellationToken.None
        );

        AssertProblem(StatusCodes.Status403Forbidden, ForbiddenDetail, result);
    }

    [Fact]
    public async Task GetSecretsAsync_WhenTheConnectionIsMissing_ReturnsNotFound()
    {
        SetupAuthorization(Operations.Read);
        SetupStore();
        MockStore
            .Setup(x =>
                x.GetSecretsProjectionOrDefaultAsync(ConnectionId, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync((ConnectionSecretsProjection?)null)
            .Verifiable();

        var result = await Handler.GetSecretsAsync(
            CreateHttpContext(),
            TenantId,
            ConnectionId,
            CancellationToken.None
        );

        AssertProblem(StatusCodes.Status404NotFound, NotFoundDetail, result);
    }

    [Fact]
    public async Task GetSecretsAsync_WhenAuthorized_ReturnsTheMetadata()
    {
        SetupAuthorization(Operations.Read);
        SetupStore();
        MockStore
            .Setup(x =>
                x.GetSecretsProjectionOrDefaultAsync(ConnectionId, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(
                new ConnectionSecretsProjection
                {
                    TenantId = TenantId,
                    ConnectionId = ConnectionId,
                    ConcurrencyToken = "secrets-ct",
                    Secrets = [CreateSharedProjection()],
                }
            )
            .Verifiable();

        var result = await Handler.GetSecretsAsync(
            CreateHttpContext(),
            TenantId,
            ConnectionId,
            CancellationToken.None
        );

        var resource = Assert.IsType<JsonHttpResult<ConnectionSecretsResource>>(result).Value;
        Assert.NotNull(resource);
        Assert.Equal(TenantId, resource.TenantId);
        Assert.Equal(ConnectionId, resource.ConnectionId);
        Assert.Equal(SecretId, Assert.Single(resource.Secrets).SecretId);
        Assert.Equal("secrets-ct", resource.ConcurrencyToken);
    }

    #endregion

    #region GetSecretAsync Tests

    [Fact]
    public async Task GetSecretAsync_WhenAuthorized_ReturnsTheMetadata()
    {
        SetupAuthorization(Operations.Read);
        SetupStore();
        MockStore
            .Setup(x =>
                x.GetSecretProjectionOrDefaultAsync(
                    ConnectionId,
                    SecretId,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(CreateSharedProjection())
            .Verifiable();

        var result = await Handler.GetSecretAsync(
            CreateHttpContext(),
            TenantId,
            ConnectionId,
            SecretId,
            CancellationToken.None
        );

        var resource = Assert.IsType<JsonHttpResult<SecretResource>>(result).Value;
        Assert.NotNull(resource);
        Assert.Equal(SecretId, resource.SecretId);
        Assert.Equal($"token-of-{SecretId}", resource.ConcurrencyToken);
    }

    [Fact]
    public async Task GetSecretAsync_WhenTheSecretIsMissing_ReturnsNotFound()
    {
        SetupAuthorization(Operations.Read);
        SetupStore();
        MockStore
            .Setup(x =>
                x.GetSecretProjectionOrDefaultAsync(
                    ConnectionId,
                    SecretId,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync((SecretMetadataProjection?)null)
            .Verifiable();

        var result = await Handler.GetSecretAsync(
            CreateHttpContext(),
            TenantId,
            ConnectionId,
            SecretId,
            CancellationToken.None
        );

        AssertProblem(StatusCodes.Status404NotFound, NotFoundDetail, result);
    }

    [Fact]
    public async Task GetSecretAsync_WhenUnauthorized_ReturnsForbidden()
    {
        SetupAuthorization(Operations.Read, AuthorizationResult.Failed());

        var result = await Handler.GetSecretAsync(
            CreateHttpContext(),
            TenantId,
            ConnectionId,
            SecretId,
            CancellationToken.None
        );

        AssertProblem(StatusCodes.Status403Forbidden, ForbiddenDetail, result);
    }

    #endregion

    #region GetPublicKeyAsync Tests

    private void SetupSecretLookup(PersistedSecret secret)
    {
        SetupStore();
        MockStore
            .Setup(x =>
                x.GetSecretOrDefaultAsync(ConnectionId, SecretId, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(
                new PersistedConnectionSecret
                {
                    TenantId = TenantId,
                    ConnectionId = ConnectionId,
                    Value = secret,
                }
            )
            .Verifiable();
    }

    private async ValueTask<IResult> GetPublicKeyAsync(CancellationToken cancellationToken) =>
        await Handler.GetPublicKeyAsync(
            CreateHttpContext(),
            TenantId,
            ConnectionId,
            SecretId,
            cancellationToken
        );

    [Fact]
    public async Task GetPublicKeyAsync_WhenUnauthorized_ReturnsForbidden()
    {
        SetupAuthorization(Operations.Read, AuthorizationResult.Failed());

        var result = await GetPublicKeyAsync(CancellationToken.None);

        AssertProblem(StatusCodes.Status403Forbidden, ForbiddenDetail, result);
    }

    [Fact]
    public async Task GetPublicKeyAsync_WhenTheSecretIsAKeyPair_ReturnsItsPublicHalf()
    {
        var secret = CreateKeyPair();
        var publicKey = new PublicKeyResource
        {
            SecretId = SecretId,
            SecretType = "ecc",
            Jwk = JsonElement.Parse("""{"kty":"EC"}"""),
            Pem = "pem",
        };
        SetupAuthorization(Operations.Read);
        SetupSecretLookup(secret);
        MockPublicKeyConverter.Setup(x => x.Convert(secret)).Returns(publicKey).Verifiable();

        var result = await GetPublicKeyAsync(CancellationToken.None);

        Assert.Same(publicKey, Assert.IsType<JsonHttpResult<PublicKeyResource>>(result).Value);
    }

    [Fact]
    public async Task GetPublicKeyAsync_WhenTheSecretIsShared_ReturnsNotFound()
    {
        var secret = CreateShared();
        SetupAuthorization(Operations.Read);
        SetupSecretLookup(secret);
        MockPublicKeyConverter
            .Setup(x => x.Convert(secret))
            .Returns((PublicKeyResource?)null)
            .Verifiable();

        var result = await GetPublicKeyAsync(CancellationToken.None);

        AssertProblem(StatusCodes.Status404NotFound, NotFoundDetail, result);
    }

    #endregion

    #region CreateSharedSecretAsync Tests

    private async ValueTask<IResult> CreateSharedAsync(
        HttpContext httpContext,
        Secret<char> value,
        DateTimeOffset expiresWhen,
        CancellationToken cancellationToken
    ) =>
        await Handler.CreateSharedSecretAsync(
            httpContext,
            TenantId,
            ConnectionId,
            new CreateConnectionSharedSecretRequest { Value = value, ExpiresWhen = expiresWhen },
            cancellationToken
        );

    [Fact]
    public async Task CreateSharedSecretAsync_WhenUnauthorized_ReturnsForbiddenAndZeroesTheValue()
    {
        var feature = new CompletableResponseFeature();
        var httpContext = CreateHttpContext();
        httpContext.Features.Set<IHttpResponseFeature>(feature);
        using var value = Secret.Create<char>(Value);
        SetupAuthorization(Operations.Create, AuthorizationResult.Failed());

        var result = await CreateSharedAsync(
            httpContext,
            value,
            Now.AddDays(1),
            CancellationToken.None
        );
        await feature.CompleteAsync(CancellationToken.None);

        AssertProblem(StatusCodes.Status403Forbidden, ForbiddenDetail, result);
        Assert.Throws<ObjectDisposedException>(() => value.Reveal().Length);
    }

    [Fact]
    public async Task CreateSharedSecretAsync_WhenTheConnectionIsMissing_ReturnsNotFound()
    {
        using var value = Secret.Create<char>(Value);
        SetupAuthorization(Operations.Create);
        SetupConnection(null);

        var result = await CreateSharedAsync(
            CreateHttpContext(),
            value,
            Now.AddDays(1),
            CancellationToken.None
        );

        AssertProblem(StatusCodes.Status404NotFound, NotFoundDetail, result);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CreateSharedSecretAsync_WhenTheStrategyPresentsNoCredential_ReturnsConflict(
        bool isRegistered
    )
    {
        using var value = Secret.Create<char>(Value);
        SetupAuthorization(Operations.Create);
        SetupConnection(CreateConnection());
        if (isRegistered)
        {
            SetupStrategy();
        }
        else
        {
            SetupUnregisteredStrategy();
        }

        var result = await CreateSharedAsync(
            CreateHttpContext(),
            value,
            Now.AddDays(1),
            CancellationToken.None
        );

        AssertProblem(StatusCodes.Status409Conflict, NoCredentialDetail, result);
    }

    [Fact]
    public async Task CreateSharedSecretAsync_WhenTheValueIsInvalid_ReturnsTheValidatorsError()
    {
        var expiresWhen = Now.AddDays(1);
        using var value = Secret.Create<char>(Value);
        SetupAuthorization(Operations.Create);
        SetupConnection(CreateConnection());
        SetupStrategy("issuer");
        SetupValidateShared(expiresWhen, Error(StatusCodes.Status400BadRequest));

        var result = await CreateSharedAsync(
            CreateHttpContext(),
            value,
            expiresWhen,
            CancellationToken.None
        );

        AssertProblem(StatusCodes.Status400BadRequest, ValidatorDetail, result);
    }

    [Fact]
    public async Task CreateSharedSecretAsync_WhenTheRequestNamesNoValue_ReturnsBadRequest()
    {
        SetupAuthorization(Operations.Create);
        SetupConnection(CreateConnection());
        SetupStrategy("issuer");

        var result = await Handler.CreateSharedSecretAsync(
            CreateHttpContext(),
            TenantId,
            ConnectionId,
            new CreateConnectionSharedSecretRequest { Value = null!, ExpiresWhen = Now.AddDays(1) },
            CancellationToken.None
        );

        AssertProblem(StatusCodes.Status400BadRequest, NoValueDetail, result);
    }

    [Fact]
    public async Task CreateSharedSecretAsync_WhenTheMintedIdentifierIsTaken_ReturnsConflict()
    {
        var expiresWhen = Now.AddDays(1);
        using var value = Secret.Create<char>(Value);
        SetupAuthorization(Operations.Create);
        SetupConnection(CreateConnection(CreateShared()));
        SetupStrategy("issuer");
        SetupValidateShared(expiresWhen);
        SetupMint("SECRET-1");

        var result = await CreateSharedAsync(
            CreateHttpContext(),
            value,
            expiresWhen,
            CancellationToken.None
        );

        AssertProblem(StatusCodes.Status409Conflict, IdentifierTakenDetail, result);
    }

    [Fact]
    public async Task CreateSharedSecretAsync_WhenValid_StoresItAndAnswersItsMetadataAlone()
    {
        var expiresWhen = Now.AddDays(1);
        var httpContext = CreateHttpContext();
        using var value = Secret.Create<char>(Value);
        SetupAuthorization(Operations.Create);
        SetupConnection(CreateConnection());
        SetupStrategy("issuer");
        SetupValidateShared(expiresWhen);
        SetupMint();
        SetupProtector();
        SetupImport(expiresWhen);
        SetupAdd();
        SetupSave();
        SetupAudit();

        var result = await CreateSharedAsync(
            httpContext,
            value,
            expiresWhen,
            CancellationToken.None
        );

        var created = Assert.IsType<Created<SecretResource>>(result);
        Assert.Equal(
            $"/tenants/{TenantId}/connections/{ConnectionId}/secrets/{NewSecretId}",
            created.Location
        );
        Assert.Equal("\"token-of-secret-new\"", httpContext.Response.Headers.ETag);
        var body = JsonSerializer.Serialize(created.Value);
        Assert.DoesNotContain(Value, body);
        Assert.DoesNotContain("envelope", body);
        var (secretId, changeType, values) = Assert.Single(Audited);
        Assert.Equal((NewSecretId, ResourceChangeTypes.Created), (secretId, changeType));
        Assert.NotNull(values);
        Assert.DoesNotContain(Value, values.Value.GetRawText());
        Assert.DoesNotContain("envelope", values.Value.GetRawText());
    }

    #endregion

    #region CreateSecretAsync Tests

    [Fact]
    public async Task CreateSecretAsync_WhenUnauthorized_ReturnsForbidden()
    {
        SetupAuthorization(Operations.Create, AuthorizationResult.Failed());

        var result = await Handler.CreateSecretAsync(
            CreateHttpContext(),
            TenantId,
            ConnectionId,
            CreateKeyPairRequest(),
            CancellationToken.None
        );

        AssertProblem(StatusCodes.Status403Forbidden, ForbiddenDetail, result);
    }

    [Fact]
    public async Task CreateSecretAsync_WhenTheStrategyPresentsNoCredential_ReturnsConflict()
    {
        SetupAuthorization(Operations.Create);
        SetupConnection(CreateConnection());
        SetupStrategy();

        var result = await Handler.CreateSecretAsync(
            CreateHttpContext(),
            TenantId,
            ConnectionId,
            CreateKeyPairRequest(),
            CancellationToken.None
        );

        AssertProblem(StatusCodes.Status409Conflict, NoCredentialDetail, result);
    }

    [Fact]
    public async Task CreateSecretAsync_WhenTheConnectionIsMissing_ReturnsNotFound()
    {
        SetupAuthorization(Operations.Create);
        SetupConnection(null);

        var result = await Handler.CreateSecretAsync(
            CreateHttpContext(),
            TenantId,
            ConnectionId,
            CreateKeyPairRequest(),
            CancellationToken.None
        );

        AssertProblem(StatusCodes.Status404NotFound, NotFoundDetail, result);
    }

    [Fact]
    public async Task CreateSecretAsync_WhenTheMintedIdentifierIsTaken_ReturnsConflict()
    {
        SetupAuthorization(Operations.Create);
        SetupConnection(CreateConnection(CreateShared()));
        SetupStrategy("issuer");
        SetupValidateCreate();
        SetupKeyType("ecc", isAsymmetric: true);
        SetupMint("SECRET-1");

        var result = await Handler.CreateSecretAsync(
            CreateHttpContext(),
            TenantId,
            ConnectionId,
            CreateKeyPairRequest(),
            CancellationToken.None
        );

        AssertProblem(StatusCodes.Status409Conflict, IdentifierTakenDetail, result);
    }

    [Fact]
    public async Task CreateSecretAsync_WhenTheRequestIsIncoherent_ReturnsTheValidatorsError()
    {
        SetupAuthorization(Operations.Create);
        SetupConnection(CreateConnection());
        SetupStrategy("issuer");
        MockSecretValidator
            .Setup(x => x.ValidateCreate(It.IsAny<CreateSecretRequest>(), Now))
            .Returns(SecretCreateValidation.Invalid(Error(StatusCodes.Status400BadRequest)))
            .Verifiable();

        var result = await Handler.CreateSecretAsync(
            CreateHttpContext(),
            TenantId,
            ConnectionId,
            CreateKeyPairRequest(),
            CancellationToken.None
        );

        AssertProblem(StatusCodes.Status400BadRequest, ValidatorDetail, result);
    }

    [Theory]
    [InlineData(
        "symmetric",
        "sig",
        "HS256",
        false,
        "A connection generates key pairs alone; store a shared secret that the provider issued at 'secrets/shared'."
    )]
    [InlineData("ecc", null, "ES256", false, KeyPairNamesItsUseDetail)]
    [InlineData("ecc", "sig", null, false, KeyPairNamesItsUseDetail)]
    [InlineData(
        "ecc",
        "sig",
        "ES256",
        true,
        "A connection's key pair cannot roll over by itself, because the provider must know the new public key first; rotate it instead."
    )]
    public async Task CreateSecretAsync_WhenItIsNoKeyPairAConnectionCanUse_ReturnsBadRequest(
        string secretType,
        string? use,
        string? algorithm,
        bool automaticRollover,
        string detail
    )
    {
        SetupAuthorization(Operations.Create);
        SetupConnection(CreateConnection());
        SetupStrategy("issuer");
        SetupValidateCreate();
        SetupKeyType(secretType, isAsymmetric: secretType != "symmetric");

        var result = await Handler.CreateSecretAsync(
            CreateHttpContext(),
            TenantId,
            ConnectionId,
            CreateKeyPairRequest(secretType, use, algorithm, automaticRollover),
            CancellationToken.None
        );

        AssertProblem(StatusCodes.Status400BadRequest, detail, result);
    }

    [Fact]
    public async Task CreateSecretAsync_WhenTheKeyCannotBeGenerated_ReturnsBadRequest()
    {
        SetupAuthorization(Operations.Create);
        SetupConnection(CreateConnection());
        SetupStrategy("issuer");
        SetupValidateCreate();
        SetupKeyType("ecc", isAsymmetric: true);
        SetupMint();
        SetupProtector();
        MockSecretGenerator
            .Setup(x => x.GenerateSecret(MockProtector.Object, It.IsAny<GenerateSecretRequest>()))
            .Throws(new ArgumentException("refused"))
            .Verifiable();

        var result = await Handler.CreateSecretAsync(
            CreateHttpContext(),
            TenantId,
            ConnectionId,
            CreateKeyPairRequest(),
            CancellationToken.None
        );

        AssertProblem(
            StatusCodes.Status400BadRequest,
            "The key pair could not be generated from the supplied parameters.",
            result
        );
    }

    [Fact]
    public async Task CreateSecretAsync_WhenValid_StoresTheKeyPairAndRevealsNoMaterial()
    {
        // A key type of another package can reveal material, which no route of a connection answers.
        using var revealed = Secret.Create<char>("revealed");
        SetupAuthorization(Operations.Create);
        SetupConnection(CreateConnection());
        SetupStrategy("issuer");
        SetupValidateCreate();
        SetupKeyType("ecc", isAsymmetric: true);
        SetupMint();
        SetupProtector();
        MockSecretGenerator
            .Setup(x =>
                x.GenerateSecret(
                    MockProtector.Object,
                    It.Is<GenerateSecretRequest>(request =>
                        request.SecretId == NewSecretId
                        && request.SecretType == "ecc"
                        && request.Use == SecretKeyUses.Signature
                        && request.Algorithm == "ES256"
                        && request.CreatedWhen == Now
                        && request.ExpiresWhen == Now.AddDays(90)
                        && request.ManagedBy == null
                    )
                )
            )
            .Returns(
                new GeneratedSecret
                {
                    Secret = CreateKeyPair(NewSecretId),
                    SecretMaterial = revealed,
                }
            )
            .Verifiable();
        SetupAdd();
        SetupSave();
        SetupAudit();

        var result = await Handler.CreateSecretAsync(
            CreateHttpContext(),
            TenantId,
            ConnectionId,
            CreateKeyPairRequest(),
            CancellationToken.None
        );

        var created = Assert.IsType<Created<SecretResource>>(result);
        Assert.Equal(NewSecretId, created.Value?.SecretId);
        Assert.DoesNotContain("revealed", JsonSerializer.Serialize(created.Value));
        Assert.Throws<ObjectDisposedException>(() => revealed.Reveal().Length);
        Assert.Equal(ResourceChangeTypes.Created, Assert.Single(Audited).ChangeType);
    }

    #endregion

    #region RotateSecretAsync Tests

    private async ValueTask<IResult> RotateAsync(
        RotateConnectionSecretRequest request,
        string? ifMatch,
        CancellationToken cancellationToken
    ) =>
        await Handler.RotateSecretAsync(
            CreateHttpContext(),
            TenantId,
            ConnectionId,
            SecretId,
            request,
            ifMatch,
            cancellationToken
        );

    [Fact]
    public async Task RotateSecretAsync_WhenTheCallerMayNotUpdate_ReturnsForbidden()
    {
        SetupAuthorization(Operations.Create);
        SetupAuthorization(Operations.Update, AuthorizationResult.Failed());

        var result = await RotateAsync(
            new RotateConnectionSecretRequest { ExpiresWhen = Now.AddDays(60) },
            ifMatch: null,
            CancellationToken.None
        );

        AssertProblem(StatusCodes.Status403Forbidden, ForbiddenDetail, result);
    }

    [Fact]
    public async Task RotateSecretAsync_WhenTheCallerMayNotCreate_ReturnsForbiddenAndZeroesTheValue()
    {
        var feature = new CompletableResponseFeature();
        var httpContext = CreateHttpContext();
        httpContext.Features.Set<IHttpResponseFeature>(feature);
        using var value = Secret.Create<char>(Value);
        SetupAuthorization(Operations.Create, AuthorizationResult.Failed());

        var result = await Handler.RotateSecretAsync(
            httpContext,
            TenantId,
            ConnectionId,
            SecretId,
            new RotateConnectionSecretRequest { Value = value, ExpiresWhen = Now.AddDays(60) },
            ifMatch: null,
            CancellationToken.None
        );
        await feature.CompleteAsync(CancellationToken.None);

        AssertProblem(StatusCodes.Status403Forbidden, ForbiddenDetail, result);
        Assert.Throws<ObjectDisposedException>(() => value.Reveal().Length);
    }

    [Fact]
    public async Task RotateSecretAsync_WhenTheConnectionIsMissing_ReturnsNotFound()
    {
        SetupAuthorization(Operations.Create, Operations.Update);
        SetupConnection(null);

        var result = await RotateAsync(
            new RotateConnectionSecretRequest { ExpiresWhen = Now.AddDays(60) },
            ifMatch: null,
            CancellationToken.None
        );

        AssertProblem(StatusCodes.Status404NotFound, NotFoundDetail, result);
    }

    [Fact]
    public async Task RotateSecretAsync_WhenTheStrategyPresentsNoCredential_ReturnsConflict()
    {
        SetupAuthorization(Operations.Create, Operations.Update);
        SetupConnection(CreateConnection(CreateShared()));
        SetupStrategy();

        var result = await RotateAsync(
            new RotateConnectionSecretRequest { ExpiresWhen = Now.AddDays(60) },
            ifMatch: null,
            CancellationToken.None
        );

        AssertProblem(StatusCodes.Status409Conflict, NoCredentialDetail, result);
    }

    [Fact]
    public async Task RotateSecretAsync_WhenTheSecretIsMissing_ReturnsNotFound()
    {
        SetupAuthorization(Operations.Create, Operations.Update);
        SetupConnection(CreateConnection());
        SetupStrategy("issuer");

        var result = await RotateAsync(
            new RotateConnectionSecretRequest { ExpiresWhen = Now.AddDays(60) },
            ifMatch: null,
            CancellationToken.None
        );

        AssertProblem(StatusCodes.Status404NotFound, NotFoundDetail, result);
    }

    [Fact]
    public async Task RotateSecretAsync_WhenIfMatchIsStale_ReturnsPreconditionFailed()
    {
        SetupAuthorization(Operations.Create, Operations.Update);
        SetupConnection(CreateConnection(CreateShared()));
        SetupStrategy("issuer");

        var result = await RotateAsync(
            new RotateConnectionSecretRequest { ExpiresWhen = Now.AddDays(60) },
            ifMatch: "\"stale\"",
            CancellationToken.None
        );

        AssertProblem(StatusCodes.Status412PreconditionFailed, StaleDetail, result);
    }

    [Theory]
    [InlineData(null, false, NoValueDetail)]
    [InlineData(
        "ignored",
        true,
        "A shared secret has no activation of its own: it is presented as soon as it is stored."
    )]
    public async Task RotateSecretAsync_WhenASharedSecretHasNoValueOrNamesAnActivation_ReturnsBadRequest(
        string? text,
        bool namesActivation,
        string detail
    )
    {
        using var value = text is null ? null : Secret.Create<char>(text);
        SetupAuthorization(Operations.Create, Operations.Update);
        SetupConnection(CreateConnection(CreateShared()));
        SetupStrategy("issuer");

        var result = await RotateAsync(
            new RotateConnectionSecretRequest
            {
                Value = value,
                ExpiresWhen = Now.AddDays(60),
                ActivatesWhen = namesActivation ? Now.AddDays(1) : null,
            },
            ifMatch: null,
            CancellationToken.None
        );

        AssertProblem(StatusCodes.Status400BadRequest, detail, result);
    }

    [Theory]
    [InlineData(
        "supplied",
        true,
        "The replacement of a key pair is generated by the server, so the request names no value."
    )]
    [InlineData(
        null,
        false,
        "The rotation of a key pair must name when its replacement activates, so that its public key can be registered at the provider first."
    )]
    public async Task RotateSecretAsync_WhenAKeyPairNamesAValueOrNoActivation_ReturnsBadRequest(
        string? text,
        bool namesActivation,
        string detail
    )
    {
        using var value = text is null ? null : Secret.Create<char>(text);
        SetupAuthorization(Operations.Create, Operations.Update);
        SetupConnection(CreateConnection(CreateKeyPair()));
        SetupStrategy("issuer");

        var result = await RotateAsync(
            new RotateConnectionSecretRequest
            {
                Value = value,
                ExpiresWhen = Now.AddDays(60),
                ActivatesWhen = namesActivation ? Now.AddDays(1) : null,
            },
            ifMatch: null,
            CancellationToken.None
        );

        AssertProblem(StatusCodes.Status400BadRequest, detail, result);
    }

    [Fact]
    public async Task RotateSecretAsync_WhenASharedSecretRotates_AddsTheReplacementAndKeepsTheRotatedOne()
    {
        var expiresWhen = Now.AddDays(60);
        using var value = Secret.Create<char>(Value);
        SetupAuthorization(Operations.Create, Operations.Update);
        SetupConnection(CreateConnection(CreateShared()));
        SetupStrategy("issuer");
        SetupValidateShared(expiresWhen);
        SetupMint();
        SetupProtector();
        SetupImport(expiresWhen);
        SetupAdd();
        SetupSave();
        SetupAudit();

        // Strict mocks: no UpdateSecretAsync setup, so changing the rotated secret would fail the test.
        var result = await RotateAsync(
            new RotateConnectionSecretRequest { Value = value, ExpiresWhen = expiresWhen },
            ifMatch: "\"token-of-secret-1\"",
            CancellationToken.None
        );

        var created = Assert.IsType<Created<SecretResource>>(result);
        Assert.Equal(NewSecretId, created.Value?.SecretId);
        var (secretId, changeType, _) = Assert.Single(Audited);
        Assert.Equal((NewSecretId, ResourceChangeTypes.Created), (secretId, changeType));
    }

    [Fact]
    public async Task RotateSecretAsync_WhenTheRotatedExpiryIsNamed_ShortensItAndAuditsBoth()
    {
        var expiresWhen = Now.AddDays(60);
        var rotatedExpiresWhen = Now.AddDays(7);
        using var value = Secret.Create<char>(Value);
        SetupAuthorization(Operations.Create, Operations.Update);
        SetupConnection(CreateConnection(CreateShared()));
        SetupStrategy("issuer");
        SetupValidateShared(expiresWhen);
        SetupMint();
        SetupProtector();
        SetupImport(expiresWhen);
        SetupAdd();
        MockStore
            .Setup(x =>
                x.UpdateSecretAsync(
                    ConnectionId,
                    It.Is<PersistedSecret>(secret =>
                        secret.SecretId == SecretId
                        && secret.ExpiresWhen == rotatedExpiresWhen
                        && secret.RetiresWhen == rotatedExpiresWhen
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        SetupSave();
        SetupAudit();

        var result = await RotateAsync(
            new RotateConnectionSecretRequest
            {
                Value = value,
                ExpiresWhen = expiresWhen,
                RotatedExpiresWhen = rotatedExpiresWhen,
            },
            ifMatch: null,
            CancellationToken.None
        );

        Assert.IsType<Created<SecretResource>>(result);
        Assert.Equal(
            [(NewSecretId, ResourceChangeTypes.Created), (SecretId, ResourceChangeTypes.Updated)],
            Audited.Select(audited => (audited.SecretId, audited.ChangeType))
        );
    }

    [Fact]
    public async Task RotateSecretAsync_WhenAKeyPairRotates_GeneratesOneLikeItThatActivatesAsNamed()
    {
        var activatesWhen = Now.AddDays(3);
        var expiresWhen = Now.AddDays(60);
        var certificate = ReadOnlyMemory<byte>.Empty;
        IReadOnlyList<ReadOnlyMemory<byte>> issuers = [];
        var publicKey = MockRepository.Create<AsymmetricSecretKey>(
            MockBehavior.Loose,
            new KeyMetadata(),
            256,
            certificate,
            issuers
        );
        publicKey.Setup(x => x.CurveName).Returns("P-256").Verifiable();
        SetupAuthorization(Operations.Create, Operations.Update);
        SetupConnection(CreateConnection(CreateKeyPair()));
        SetupStrategy("issuer");
        MockSecretSerializer
            .Setup(x =>
                x.DeserializePublicSecret(It.Is<PersistedSecret>(s => s.SecretId == SecretId))
            )
            .Returns(publicKey.Object)
            .Verifiable();
        SetupValidateCreate();
        SetupKeyType("ecc", isAsymmetric: true);
        SetupMint();
        SetupProtector();
        MockSecretGenerator
            .Setup(x =>
                x.GenerateSecret(
                    MockProtector.Object,
                    It.Is<GenerateSecretRequest>(request =>
                        request.SecretType == "ecc"
                        && request.GenerationParameters.KeySizeBits == 256
                        && request.GenerationParameters.Curve == "P-256"
                        && request.Use == SecretKeyUses.Signature
                        && request.Algorithm == "ES256"
                        && request.ActivatesWhen == activatesWhen
                        && request.ExpiresWhen == expiresWhen
                    )
                )
            )
            .Returns(
                new GeneratedSecret { Secret = CreateKeyPair(NewSecretId), SecretMaterial = null }
            )
            .Verifiable();
        SetupAdd();
        SetupSave();
        SetupAudit();

        var result = await RotateAsync(
            new RotateConnectionSecretRequest
            {
                ExpiresWhen = expiresWhen,
                ActivatesWhen = activatesWhen,
            },
            ifMatch: null,
            CancellationToken.None
        );

        Assert.IsType<Created<SecretResource>>(result);
    }

    #endregion

    #region UpdateSecretAsync Tests

    private async ValueTask<IResult> UpdateAsync(
        UpdateSecretRequest request,
        string? ifMatch,
        CancellationToken cancellationToken
    ) =>
        await Handler.UpdateSecretAsync(
            CreateHttpContext(),
            TenantId,
            ConnectionId,
            SecretId,
            request,
            ifMatch,
            cancellationToken
        );

    [Fact]
    public async Task UpdateSecretAsync_WhenUnauthorized_ReturnsForbidden()
    {
        SetupAuthorization(Operations.Update, AuthorizationResult.Failed());

        var result = await UpdateAsync(
            new UpdateSecretRequest { ExpiresWhen = Now.AddDays(5) },
            ifMatch: null,
            CancellationToken.None
        );

        AssertProblem(StatusCodes.Status403Forbidden, ForbiddenDetail, result);
    }

    [Fact]
    public async Task UpdateSecretAsync_WhenTheConnectionIsMissing_ReturnsNotFound()
    {
        SetupAuthorization(Operations.Update);
        SetupConnection(null);

        var result = await UpdateAsync(
            new UpdateSecretRequest { ExpiresWhen = Now.AddDays(5) },
            ifMatch: null,
            CancellationToken.None
        );

        AssertProblem(StatusCodes.Status404NotFound, NotFoundDetail, result);
    }

    [Fact]
    public async Task UpdateSecretAsync_WhenTheSecretIsMissing_ReturnsNotFound()
    {
        SetupAuthorization(Operations.Update);
        SetupConnection(CreateConnection());
        SetupStrategy("issuer");

        var result = await UpdateAsync(
            new UpdateSecretRequest { ExpiresWhen = Now.AddDays(5) },
            ifMatch: null,
            CancellationToken.None
        );

        AssertProblem(StatusCodes.Status404NotFound, NotFoundDetail, result);
    }

    [Fact]
    public async Task UpdateSecretAsync_WhenTheStrategyPresentsNoCredential_ReturnsConflict()
    {
        SetupAuthorization(Operations.Update);
        SetupConnection(CreateConnection());
        SetupStrategy();

        var result = await UpdateAsync(
            new UpdateSecretRequest { ExpiresWhen = Now.AddDays(5) },
            ifMatch: null,
            CancellationToken.None
        );

        AssertProblem(StatusCodes.Status409Conflict, NoCredentialDetail, result);
    }

    [Fact]
    public async Task UpdateSecretAsync_WhenIfMatchIsStale_ReturnsPreconditionFailed()
    {
        SetupAuthorization(Operations.Update);
        SetupConnection(CreateConnection(CreateShared()));
        SetupStrategy("issuer");

        var result = await UpdateAsync(
            new UpdateSecretRequest { ExpiresWhen = Now.AddDays(5) },
            ifMatch: "\"stale\"",
            CancellationToken.None
        );

        AssertProblem(StatusCodes.Status412PreconditionFailed, StaleDetail, result);
    }

    [Theory]
    [InlineData(null, "ES256")]
    [InlineData("sig", null)]
    public async Task UpdateSecretAsync_WhenAKeyPairLosesItsUseOrAlgorithm_ReturnsBadRequest(
        string? use,
        string? algorithm
    )
    {
        SetupAuthorization(Operations.Update);
        SetupConnection(CreateConnection(CreateKeyPair()));
        SetupStrategy("issuer");

        var result = await UpdateAsync(
            new UpdateSecretRequest
            {
                Use = use,
                Algorithm = algorithm,
                ExpiresWhen = Now.AddDays(5),
            },
            ifMatch: null,
            CancellationToken.None
        );

        AssertProblem(StatusCodes.Status400BadRequest, KeyPairNamesItsUseDetail, result);
    }

    [Fact]
    public async Task UpdateSecretAsync_WhenTheValidatorRefusesTheMetadata_ReturnsItsError()
    {
        SetupAuthorization(Operations.Update);
        SetupConnection(CreateConnection(CreateShared()));
        SetupStrategy("issuer");
        MockSecretValidator
            .Setup(x =>
                x.ValidateUpdate(It.IsAny<PersistedSecret>(), It.IsAny<UpdateSecretRequest>())
            )
            .Returns(Error(StatusCodes.Status400BadRequest))
            .Verifiable();

        var result = await UpdateAsync(
            new UpdateSecretRequest { ExpiresWhen = Now.AddDays(5) },
            ifMatch: null,
            CancellationToken.None
        );

        AssertProblem(StatusCodes.Status400BadRequest, ValidatorDetail, result);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(90)]
    public async Task UpdateSecretAsync_WhenASharedSecretsExpiryChanges_RetiresItAtTheExpiry(
        int days
    )
    {
        var expiresWhen = Now.AddDays(days);
        SetupAuthorization(Operations.Update);
        SetupConnection(CreateConnection(CreateShared()));
        SetupStrategy("issuer");
        MockSecretValidator
            .Setup(x =>
                x.ValidateUpdate(
                    It.IsAny<PersistedSecret>(),
                    It.Is<UpdateSecretRequest>(request => request.RetiresWhen == expiresWhen)
                )
            )
            .Returns((ManagementError?)null)
            .Verifiable();
        MockStore
            .Setup(x =>
                x.UpdateSecretAsync(
                    ConnectionId,
                    It.Is<PersistedSecret>(secret =>
                        secret.SecretId == SecretId
                        && secret.ExpiresWhen == expiresWhen
                        && secret.RetiresWhen == expiresWhen
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        SetupSave();
        SetupAudit();

        var result = await UpdateAsync(
            new UpdateSecretRequest { ExpiresWhen = expiresWhen },
            ifMatch: null,
            CancellationToken.None
        );

        Assert.IsType<NoContent>(result);
        Assert.Equal(ResourceChangeTypes.Updated, Assert.Single(Audited).ChangeType);
    }

    [Theory]
    [InlineData("enc", null, false, false)]
    [InlineData(null, "PS256", false, false)]
    [InlineData(null, null, true, false)]
    [InlineData(null, null, false, true)]
    public async Task UpdateSecretAsync_WhenASharedSecretNamesMoreThanItsExpiry_ReturnsBadRequest(
        string? use,
        string? algorithm,
        bool namesActivation,
        bool namesRetirement
    )
    {
        SetupAuthorization(Operations.Update);
        SetupConnection(CreateConnection(CreateShared()));
        SetupStrategy("issuer");

        var result = await UpdateAsync(
            new UpdateSecretRequest
            {
                Use = use,
                Algorithm = algorithm,
                ActivatesWhen = namesActivation ? Now.AddDays(1) : null,
                RetiresWhen = namesRetirement ? Now.AddDays(2) : null,
                ExpiresWhen = Now.AddDays(5),
            },
            ifMatch: null,
            CancellationToken.None
        );

        AssertProblem(
            StatusCodes.Status400BadRequest,
            "A connection's shared secret takes no use, algorithm, activation or retirement: its expiry alone changes.",
            result
        );
    }

    #endregion

    #region DeleteSecretAsync Tests

    private async ValueTask<IResult> DeleteAsync(CancellationToken cancellationToken) =>
        await Handler.DeleteSecretAsync(
            CreateHttpContext(),
            TenantId,
            ConnectionId,
            SecretId,
            cancellationToken
        );

    [Fact]
    public async Task DeleteSecretAsync_WhenUnauthorized_ReturnsForbidden()
    {
        SetupAuthorization(Operations.Delete, AuthorizationResult.Failed());

        var result = await DeleteAsync(CancellationToken.None);

        AssertProblem(StatusCodes.Status403Forbidden, ForbiddenDetail, result);
    }

    [Fact]
    public async Task DeleteSecretAsync_WhenTheConnectionIsMissing_ReturnsNotFound()
    {
        SetupAuthorization(Operations.Delete);
        SetupConnection(null);

        var result = await DeleteAsync(CancellationToken.None);

        AssertProblem(StatusCodes.Status404NotFound, NotFoundDetail, result);
    }

    [Fact]
    public async Task DeleteSecretAsync_WhenTheConnectionHoldsIt_RemovesItWhateverItsStrategy()
    {
        // Strict mocks: no catalog setup, so the removal never depends on the strategy.
        SetupAuthorization(Operations.Delete);
        SetupConnection(CreateConnection(CreateShared()));
        MockStore
            .Setup(x => x.RemoveSecretAsync(ConnectionId, SecretId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true)
            .Verifiable();
        SetupSave();
        SetupAudit();

        var result = await DeleteAsync(CancellationToken.None);

        Assert.IsType<NoContent>(result);
        Assert.Equal(ResourceChangeTypes.Deleted, Assert.Single(Audited).ChangeType);
    }

    [Theory]
    [InlineData(true, StatusCodes.Status404NotFound, NotFoundDetail)]
    [InlineData(false, StatusCodes.Status409Conflict, NoCredentialDetail)]
    public async Task DeleteSecretAsync_WhenTheConnectionLacksIt_AnswersByItsStrategy(
        bool presentsCredential,
        int statusCode,
        string detail
    )
    {
        SetupAuthorization(Operations.Delete);
        SetupConnection(CreateConnection());
        SetupStrategy(presentsCredential ? ["issuer"] : []);

        var result = await DeleteAsync(CancellationToken.None);

        AssertProblem(statusCode, detail, result);
    }

    #endregion

    #region Map Tests

    [Theory]
    [InlineData("GET", "", new[] { 401, 403, 404 })]
    [InlineData("POST", "", new[] { 400, 401, 403, 404, 409, 412, 415 })]
    [InlineData("POST", "/shared", new[] { 400, 401, 403, 404, 409, 412, 415 })]
    [InlineData("GET", "/{secretId}", new[] { 401, 403, 404 })]
    [InlineData("GET", "/{secretId}/public-key", new[] { 401, 403, 404 })]
    [InlineData("POST", "/{secretId}/rotate", new[] { 400, 401, 403, 404, 409, 412, 415 })]
    [InlineData("PUT", "/{secretId}", new[] { 400, 401, 403, 404, 409, 412, 415 })]
    [InlineData("DELETE", "/{secretId}", new[] { 401, 403, 404, 409, 412 })]
    public async Task Map_Always_DeclaresAndDescribesEveryProblemARouteAnswers(
        string httpMethod,
        string routePattern,
        int[] statusCodes
    )
    {
        var pattern = $"/connections/{{connectionId}}/secrets{routePattern}";

        Assert.Equal(
            statusCodes,
            await EndpointProblemMetadata.ReadStatusCodesAsync(
                Handler,
                httpMethod,
                pattern,
                CancellationToken.None
            )
        );
        Assert.Empty(
            await EndpointProblemMetadata.ReadUndescribedStatusCodesAsync(
                Handler,
                httpMethod,
                pattern,
                CancellationToken.None
            )
        );
    }

    #endregion
}
