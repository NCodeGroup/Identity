// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Microsoft.AspNetCore.Http;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Management.Endpoints.Clients;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Secrets.Persistence;
using NCode.Identity.Secrets.Persistence.DataContracts;
using NCode.Identity.Settings;
using NCode.Jose.Json;
using NCode.Secrets;

namespace NCode.Identity.OpenId.Management.Endpoints.Connections;

public sealed class DefaultConnectionValidatorTests : IDisposable
{
    private const string TenantId = "tenant-1";
    private const string StrategyName = "test";
    private const string CurrentOptions =
        """{"issuer":"https://idp.example.test","client_id":"client-1"}""";

    private MockRepository MockRepository { get; }
    private Mock<IConnectionStrategyCatalog> MockCatalog { get; }
    private Mock<IConnectionStrategy> MockStrategy { get; }
    private Mock<IStoreManager> MockStoreManager { get; }
    private Mock<IConnectionStore> MockConnectionStore { get; }
    private Mock<IClientSettingsEvaluator> MockSettingsEvaluator { get; }
    private Mock<IReadOnlySettingCollection> MockTenantSettings { get; }
    private Mock<IConnectionDependentSource> MockDependentSource { get; }
    private List<IConnectionDependentSource> DependentSources { get; } = [];
    private DefaultConnectionValidator Validator => CreateValidator();

    public DefaultConnectionValidatorTests()
    {
        MockRepository = new MockRepository(MockBehavior.Strict);
        MockCatalog = MockRepository.Create<IConnectionStrategyCatalog>();
        MockStrategy = MockRepository.Create<IConnectionStrategy>();
        MockStoreManager = MockRepository.Create<IStoreManager>();
        MockConnectionStore = MockRepository.Create<IConnectionStore>();
        MockSettingsEvaluator = MockRepository.Create<IClientSettingsEvaluator>();
        MockTenantSettings = MockRepository.Create<IReadOnlySettingCollection>();
        MockDependentSource = MockRepository.Create<IConnectionDependentSource>();
    }

    private DefaultConnectionValidator CreateValidator() =>
        new(
            MockCatalog.Object,
            MockSettingsEvaluator.Object,
            new ConnectionDependentSources(DependentSources)
        );

    public void Dispose()
    {
        MockRepository.Verify();
    }

    #region Helpers

    private static PersistedConnection CreateConnection(
        string name = "corp",
        string strategy = StrategyName,
        string displayName = "Corporate",
        JsonElement? options = null
    ) =>
        new PersistedConnectionBuilder
        {
            TenantId = TenantId,
            ConnectionId = "connection-1",
            Name = name,
            Strategy = strategy,
            DisplayName = displayName,
            Options = options ?? JsonSerializer.SerializeToElement(new { store = "default" }),
        }.Build();

    private void SetupStore(PersistedConnection? existing)
    {
        MockStoreManager
            .Setup(x => x.GetStore<IConnectionStore>())
            .Returns(MockConnectionStore.Object)
            .Verifiable();
        MockConnectionStore
            .Setup(x =>
                x.GetByNameOrDefaultAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(existing)
            .Verifiable();
    }

    private void SetupTenantSettings(IReadOnlySettingCollection? tenantSettings) =>
        MockSettingsEvaluator
            .Setup(x =>
                x.MergeTenantSettingsAsync(
                    TenantId,
                    MockStoreManager.Object,
                    CancellationToken.None
                )
            )
            .ReturnsAsync(tenantSettings)
            .Verifiable();

    private void SetupStrategy(string? optionsError)
    {
        SetupTenantSettings(MockTenantSettings.Object);
        var strategy = MockStrategy.Object;
        MockCatalog
            .Setup(x => x.TryGetStrategy(StrategyName, out strategy))
            .Returns(true)
            .Verifiable();
        MockStrategy
            .Setup(x => x.ValidateOptions(It.IsAny<JsonElement>(), MockTenantSettings.Object))
            .Returns(optionsError)
            .Verifiable();
    }

    // Only an update compares the options with the stored ones.
    private void SetupOptionsChange(string? changeError = null, bool hasDependents = false) =>
        MockStrategy
            .Setup(x =>
                x.ValidateOptionsChange(
                    It.IsAny<JsonElement>(),
                    It.IsAny<JsonElement>(),
                    hasDependents
                )
            )
            .Returns(changeError)
            .Verifiable();

    private async ValueTask<ManagementError?> ValidateIssuerChangeAsync(
        string proposedOptions,
        PersistedSecret[] secrets,
        string? issuerOption,
        CancellationToken cancellationToken
    )
    {
        SetupStrategy(null);
        SetupOptionsChange();
        // The validator reads the member only for a connection that holds a shared secret.
        if (secrets.Any(secret => secret.SecretType == SecretTypes.Symmetric))
        {
            MockStrategy.Setup(x => x.IssuerOption).Returns(issuerOption).Verifiable();
        }
        var connection = new PersistedConnectionBuilder
        {
            TenantId = TenantId,
            Strategy = StrategyName,
            Options = JsonElement.Parse(proposedOptions),
            Secrets = secrets,
        }.Build();

        return await Validator.ValidateUpdateAsync(
            connection,
            JsonElement.Parse(CurrentOptions),
            MockStoreManager.Object,
            cancellationToken
        );
    }

    private static PersistedSecret CreateSharedSecret() => new PersistedSecretBuilder().Build();

    private static PersistedSecret CreateKeyPair() =>
        new PersistedSecretBuilder
        {
            SecretType = "ecc",
            SecretEncoding = SecretEncodings.Pkcs8,
            PublicKey = "public-key",
        }.Build();

    #endregion

    #region ValidateCreateAsync Tests

    [Fact]
    public async Task ValidateCreateAsync_InvalidName_ReturnsBadRequest()
    {
        var result = await Validator.ValidateCreateAsync(
            CreateConnection(name: "-bad"),
            MockStoreManager.Object,
            CancellationToken.None
        );

        Assert.NotNull(result);
        Assert.Equal(StatusCodes.Status400BadRequest, result.StatusCode);
    }

    [Fact]
    public async Task ValidateCreateAsync_NameInUse_ReturnsConflict()
    {
        SetupStore(CreateConnection());
        SetupStrategy(null);

        var result = await Validator.ValidateCreateAsync(
            CreateConnection(),
            MockStoreManager.Object,
            CancellationToken.None
        );

        Assert.NotNull(result);
        Assert.Equal(StatusCodes.Status409Conflict, result.StatusCode);
    }

    [Fact]
    public async Task ValidateCreateAsync_UnregisteredStrategy_ReturnsBadRequest()
    {
        SetupTenantSettings(MockTenantSettings.Object);
        IConnectionStrategy? missing = null;
        MockCatalog
            .Setup(x => x.TryGetStrategy("unknown", out missing))
            .Returns(false)
            .Verifiable();

        var result = await Validator.ValidateCreateAsync(
            CreateConnection(strategy: "unknown"),
            MockStoreManager.Object,
            CancellationToken.None
        );

        Assert.NotNull(result);
        Assert.Equal(StatusCodes.Status400BadRequest, result.StatusCode);
    }

    [Fact]
    public async Task ValidateCreateAsync_InvalidOptions_ReturnsStrategyError()
    {
        SetupStrategy("The options are invalid.");

        var result = await Validator.ValidateCreateAsync(
            CreateConnection(options: JsonElements.EmptyObject),
            MockStoreManager.Object,
            CancellationToken.None
        );

        Assert.NotNull(result);
        Assert.Equal(StatusCodes.Status400BadRequest, result.StatusCode);
        Assert.Equal("The options are invalid.", result.Detail);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("bad\nname")]
    public async Task ValidateCreateAsync_InvalidDisplayName_ReturnsBadRequest(string displayName)
    {
        SetupStrategy(null);

        var result = await Validator.ValidateCreateAsync(
            CreateConnection(displayName: displayName),
            MockStoreManager.Object,
            CancellationToken.None
        );

        Assert.NotNull(result);
        Assert.Equal(StatusCodes.Status400BadRequest, result.StatusCode);
    }

    [Fact]
    public async Task ValidateCreateAsync_DisplayNameTooLong_ReturnsBadRequest()
    {
        SetupStrategy(null);

        var result = await Validator.ValidateCreateAsync(
            CreateConnection(displayName: new string('a', 301)),
            MockStoreManager.Object,
            CancellationToken.None
        );

        Assert.NotNull(result);
        Assert.Equal(StatusCodes.Status400BadRequest, result.StatusCode);
    }

    [Fact]
    public async Task ValidateCreateAsync_NameInUseAndUnregisteredStrategy_ReturnsBadRequest()
    {
        SetupTenantSettings(MockTenantSettings.Object);
        IConnectionStrategy? missing = null;
        MockCatalog
            .Setup(x => x.TryGetStrategy("unknown", out missing))
            .Returns(false)
            .Verifiable();

        var result = await Validator.ValidateCreateAsync(
            CreateConnection(strategy: "unknown"),
            MockStoreManager.Object,
            CancellationToken.None
        );

        Assert.NotNull(result);
        Assert.Equal(StatusCodes.Status400BadRequest, result.StatusCode);
    }

    [Fact]
    public async Task ValidateCreateAsync_NameInUseAndInvalidDisplayName_ReturnsBadRequest()
    {
        SetupStrategy(null);

        var result = await Validator.ValidateCreateAsync(
            CreateConnection(displayName: " "),
            MockStoreManager.Object,
            CancellationToken.None
        );

        Assert.NotNull(result);
        Assert.Equal(StatusCodes.Status400BadRequest, result.StatusCode);
    }

    [Fact]
    public async Task ValidateCreateAsync_ValidConnection_ReturnsNull()
    {
        SetupStore(null);
        SetupStrategy(null);

        var result = await Validator.ValidateCreateAsync(
            CreateConnection(),
            MockStoreManager.Object,
            CancellationToken.None
        );

        Assert.Null(result);
    }

    [Fact]
    public async Task ValidateCreateAsync_MissingTenant_ReturnsNotFound()
    {
        SetupTenantSettings(null);

        var result = await Validator.ValidateCreateAsync(
            CreateConnection(),
            MockStoreManager.Object,
            CancellationToken.None
        );

        Assert.NotNull(result);
        Assert.Equal(StatusCodes.Status404NotFound, result.StatusCode);
    }

    // The management route group's filter answers the exception with 409, so the validator lets it through.
    [Fact]
    public async Task ValidateCreateAsync_UnreadableTenantSettings_LetsTheFailureThrough()
    {
        var failure = new UnreadableSettingsException(
            OpenIdSettingScopes.Tenant,
            TenantId,
            new JsonException("The document is unreadable.")
        );
        MockSettingsEvaluator
            .Setup(x =>
                x.MergeTenantSettingsAsync(
                    TenantId,
                    MockStoreManager.Object,
                    CancellationToken.None
                )
            )
            .ThrowsAsync(failure)
            .Verifiable();

        var exception = await Assert.ThrowsAsync<UnreadableSettingsException>(async () =>
            await Validator.ValidateCreateAsync(
                CreateConnection(),
                MockStoreManager.Object,
                CancellationToken.None
            )
        );

        Assert.Same(failure, exception);
    }

    #endregion

    #region ValidateUpdateAsync Tests

    [Fact]
    public async Task ValidateUpdateAsync_MissingTenant_ReturnsNotFound()
    {
        SetupTenantSettings(null);

        var result = await Validator.ValidateUpdateAsync(
            CreateConnection(),
            JsonElements.EmptyObject,
            MockStoreManager.Object,
            CancellationToken.None
        );

        Assert.NotNull(result);
        Assert.Equal(StatusCodes.Status404NotFound, result.StatusCode);
    }

    [Fact]
    public async Task ValidateUpdateAsync_UnregisteredStrategy_ReturnsBadRequest()
    {
        SetupTenantSettings(MockTenantSettings.Object);
        IConnectionStrategy? missing = null;
        MockCatalog
            .Setup(x => x.TryGetStrategy("unknown", out missing))
            .Returns(false)
            .Verifiable();

        var result = await Validator.ValidateUpdateAsync(
            CreateConnection(strategy: "unknown"),
            JsonElements.EmptyObject,
            MockStoreManager.Object,
            CancellationToken.None
        );

        Assert.NotNull(result);
        Assert.Equal(StatusCodes.Status400BadRequest, result.StatusCode);
    }

    [Fact]
    public async Task ValidateUpdateAsync_InvalidOptions_ReturnsStrategyError()
    {
        SetupStrategy("The options are invalid.");

        var result = await Validator.ValidateUpdateAsync(
            CreateConnection(options: JsonElements.EmptyObject),
            JsonElements.EmptyObject,
            MockStoreManager.Object,
            CancellationToken.None
        );

        Assert.NotNull(result);
        Assert.Equal("The options are invalid.", result.Detail);
    }

    [Fact]
    public async Task ValidateUpdateAsync_ChangedOptionsTheStrategyRefuses_ReturnsBadRequest()
    {
        SetupStrategy(null);
        SetupOptionsChange("The store of a local connection cannot change.");

        var result = await Validator.ValidateUpdateAsync(
            CreateConnection(),
            JsonSerializer.SerializeToElement(new { store = "other" }),
            MockStoreManager.Object,
            CancellationToken.None
        );

        Assert.NotNull(result);
        Assert.Equal(StatusCodes.Status400BadRequest, result.StatusCode);
        Assert.Equal("The store of a local connection cannot change.", result.Detail);
    }

    [Fact]
    public async Task ValidateUpdateAsync_WhenTheConnectionHasDependents_PassesItToTheStrategy()
    {
        DependentSources.Add(MockDependentSource.Object);
        var connection = CreateConnection();
        MockDependentSource
            .Setup(x =>
                x.HasDependentsAsync(MockStoreManager.Object, connection, CancellationToken.None)
            )
            .ReturnsAsync(true)
            .Verifiable();
        SetupStrategy(null);
        SetupOptionsChange("The store of a local connection cannot change.", hasDependents: true);

        var result = await Validator.ValidateUpdateAsync(
            connection,
            JsonSerializer.SerializeToElement(new { store = "other" }),
            MockStoreManager.Object,
            CancellationToken.None
        );

        Assert.NotNull(result);
        Assert.Equal("The store of a local connection cannot change.", result.Detail);
    }

    [Fact]
    public async Task ValidateUpdateAsync_ChangedDisplayName_ReturnsNull()
    {
        SetupStrategy(null);
        SetupOptionsChange();

        var result = await Validator.ValidateUpdateAsync(
            CreateConnection(displayName: "Corporate Sign-in"),
            JsonSerializer.SerializeToElement(new { store = "default" }),
            MockStoreManager.Object,
            CancellationToken.None
        );

        Assert.Null(result);
    }

    [Theory]
    [InlineData("""{"issuer":"https://attacker.example.test","client_id":"client-1"}""")]
    [InlineData("""{"client_id":"client-1"}""")]
    public async Task ValidateUpdateAsync_WhenTheIssuerChangesAndASharedSecretIsHeld_ReturnsConflict(
        string proposedOptions
    )
    {
        var error = await ValidateIssuerChangeAsync(
            proposedOptions,
            [CreateKeyPair(), CreateSharedSecret()],
            issuerOption: "issuer",
            CancellationToken.None
        );

        Assert.NotNull(error);
        Assert.Equal(StatusCodes.Status409Conflict, error.StatusCode);
        Assert.Contains("'issuer'", error.Detail);
    }

    [Fact]
    public async Task ValidateUpdateAsync_WhenTheIssuerChangesAndAnExpiredSharedSecretIsHeld_ReturnsConflict()
    {
        var expired = CreateSharedSecret() with { ExpiresWhen = DateTimeOffset.UnixEpoch };

        var error = await ValidateIssuerChangeAsync(
            """{"issuer":"https://other.example.test","client_id":"client-1"}""",
            [expired],
            issuerOption: "issuer",
            CancellationToken.None
        );

        Assert.NotNull(error);
        Assert.Equal(StatusCodes.Status409Conflict, error.StatusCode);
    }

    [Fact]
    public async Task ValidateUpdateAsync_WhenAnotherMemberChangesAndASharedSecretIsHeld_ReturnsNull()
    {
        var error = await ValidateIssuerChangeAsync(
            """{"client_id":"client-2","issuer":"https://idp.example.test"}""",
            [CreateSharedSecret()],
            issuerOption: "issuer",
            CancellationToken.None
        );

        Assert.Null(error);
    }

    [Fact]
    public async Task ValidateUpdateAsync_WhenTheIssuerChangesAndOnlyAKeyPairIsHeld_ReturnsNull()
    {
        // A key pair proves itself with a signature, so the new provider learns nothing it could present elsewhere.
        var error = await ValidateIssuerChangeAsync(
            """{"issuer":"https://other.example.test","client_id":"client-1"}""",
            [CreateKeyPair()],
            issuerOption: "issuer",
            CancellationToken.None
        );

        Assert.Null(error);
    }

    [Fact]
    public async Task ValidateUpdateAsync_WhenTheStrategyNamesNoIssuer_ReturnsNull()
    {
        var error = await ValidateIssuerChangeAsync(
            """{"issuer":"https://other.example.test","client_id":"client-1"}""",
            [CreateSharedSecret()],
            issuerOption: null,
            CancellationToken.None
        );

        Assert.Null(error);
    }

    #endregion
}
