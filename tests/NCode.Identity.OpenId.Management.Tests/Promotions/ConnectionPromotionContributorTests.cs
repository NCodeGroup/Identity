// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using NCode.Buffers;
using NCode.Identity.Cryptography;
using NCode.Identity.Events.Audit;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Management.Auditing;
using NCode.Identity.OpenId.Management.Contracts.Tenants;
using NCode.Identity.OpenId.Management.Endpoints.Connections;
using NCode.Identity.OpenId.Persistence;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.OpenId.Persistence.Tenants;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Secrets.Persistence.DataContracts;
using NCode.Identity.Settings;
using NCode.Jose.Json;

namespace NCode.Identity.OpenId.Management.Promotions;

public sealed class ConnectionPromotionContributorTests : IDisposable
{
    private const string TeamId = "team-1";
    private const string SourceTenantId = "source-tenant";
    private const string TargetTenantId = "target-tenant";
    private const string StrategyName = "local";
    private const string MintedId = "minted-id";

    private MockRepository MockRepository { get; } = new(MockBehavior.Strict);
    private Mock<IPromotedSettingsComposer> MockPromotedSettingsComposer { get; }
    private Mock<ISettingSerializer> MockSettingSerializer { get; }
    private Mock<IConnectionStrategyCatalog> MockStrategyCatalog { get; }
    private Mock<IConnectionStrategy> MockStrategy { get; }
    private Mock<IEffectiveSettingsResolver> MockEffectiveSettingsResolver { get; }
    private Mock<IReadOnlySettingCollection> MockTeamSettings { get; }
    private Mock<IReadOnlySettingCollection> MockTenantSettings { get; }
    private Mock<ICryptoService> MockCryptoService { get; }
    private Mock<IStoreManager> MockStoreManager { get; }
    private Mock<IConnectionStore> MockConnectionStore { get; }
    private Mock<IAmbientTenantAccessor> MockAmbientTenantAccessor { get; }
    private Mock<ISupportTenantId> MockTeamNode { get; }
    private Mock<ISupportTenantId> MockTargetTenantNode { get; }
    private TenantConfigurationDocument SourceDocument { get; } = CreateDocument();
    private JsonException? TenantSettingsError { get; set; }

    public ConnectionPromotionContributorTests()
    {
        MockPromotedSettingsComposer = MockRepository.Create<IPromotedSettingsComposer>();
        MockSettingSerializer = MockRepository.Create<ISettingSerializer>();
        MockStrategyCatalog = MockRepository.Create<IConnectionStrategyCatalog>();
        MockStrategy = MockRepository.Create<IConnectionStrategy>();
        MockEffectiveSettingsResolver = MockRepository.Create<IEffectiveSettingsResolver>();
        MockTeamSettings = MockRepository.Create<IReadOnlySettingCollection>();
        MockTenantSettings = MockRepository.Create<IReadOnlySettingCollection>();
        MockCryptoService = MockRepository.Create<ICryptoService>();
        MockStoreManager = MockRepository.Create<IStoreManager>();
        MockConnectionStore = MockRepository.Create<IConnectionStore>();
        MockAmbientTenantAccessor = MockRepository.Create<IAmbientTenantAccessor>();
        MockTeamNode = MockRepository.Create<ISupportTenantId>();
        MockTargetTenantNode = MockRepository.Create<ISupportTenantId>();
    }

    public void Dispose() => MockRepository.Verify();

    private void SetupStores() =>
        MockStoreManager
            .Setup(x => x.GetStore<IConnectionStore>())
            .Returns(MockConnectionStore.Object)
            .Verifiable();

    // The strategies judge the promoted options against the settings the target tenant has once promoted.
    private void SetupTenantSettings()
    {
        MockEffectiveSettingsResolver
            .Setup(x => x.ResolveTeamAsync(TeamId, CancellationToken.None))
            .ReturnsAsync(MockTeamSettings.Object)
            .Verifiable();
        MockEffectiveSettingsResolver
            .Setup(x =>
                x.Resolve(
                    MockTeamSettings.Object,
                    OpenIdSettingScopes.Tenant,
                    It.Is<JsonElement>(document =>
                        JsonElement.DeepEquals(document, PromotedTenantSettings)
                    )
                )
            )
            .Returns(() =>
                TenantSettingsError is null ? MockTenantSettings.Object : throw TenantSettingsError
            )
            .Verifiable();
    }

    private void SetupScopes()
    {
        SetupTenantSettings();

        var scope = MockRepository.Create<IDisposable>();
        scope.Setup(x => x.Dispose()).Verifiable();
        MockAmbientTenantAccessor
            .Setup(x => x.BeginScope(TargetTenantId))
            .Returns(scope.Object)
            .Verifiable();
    }

    private ConnectionPromotionContributor CreateContributor(
        IConnectionDependentSource[]? dependentSources = null
    ) =>
        new(
            MockPromotedSettingsComposer.Object,
            MockSettingSerializer.Object,
            MockStrategyCatalog.Object,
            MockEffectiveSettingsResolver.Object,
            MockCryptoService.Object,
            new ConnectionDependentSources(dependentSources ?? [])
        );

    // Differs from the target tenant's stored settings, so a test tells which of the two judged the options.
    private static JsonElement PromotedTenantSettings { get; } =
        JsonElement.Parse("""{"promoted":true}""");

    private static PersistedTenant CreateTenant(string tenantId) =>
        new PersistedTenantBuilder { TenantId = tenantId, TeamId = TeamId }.Build();

    private TenantPromotionContext CreateContext() =>
        new()
        {
            Source = SourceDocument,
            TargetTenant = CreateTenant(TargetTenantId),
            TeamNode = MockTeamNode.Object,
            TargetTenantNode = MockTargetTenantNode.Object,
            StoreManager = MockStoreManager.Object,
            AmbientTenantAccessor = MockAmbientTenantAccessor.Object,
            JsonSerializerOptions = new JsonSerializerOptions(),
            EnvironmentSettings = [],
            TargetTenantSettings = PromotedTenantSettings,
        };

    private static TenantConfigurationDocument CreateDocument() =>
        new()
        {
            SourceTenantId = SourceTenantId,
            Region = "region-1",
            Settings = JsonElements.EmptyObject,
            Clients = [],
            ClientGrants = [],
            ResourceServers = [],
        };

    private static TenantConfigurationConnection CreateSource(
        string name = "Corp",
        string strategy = StrategyName,
        string displayName = "Corporate",
        bool isEnabled = true,
        string optionsJson = """{"store":"default"}""",
        string settingsJson = "{}"
    ) =>
        new()
        {
            Name = name,
            Strategy = strategy,
            DisplayName = displayName,
            IsEnabled = isEnabled,
            Options = JsonElement.Parse(optionsJson),
            Settings = JsonElement.Parse(settingsJson),
        };

    private static PersistedConnection CreateTarget(
        string name = "corp",
        string strategy = StrategyName,
        string displayName = "Corporate",
        bool isEnabled = true,
        string optionsJson = """{"store":"default"}""",
        string settingsJson = "{}",
        bool isSystem = false,
        IReadOnlyCollection<PersistedSecret>? secrets = null
    ) =>
        new PersistedConnectionBuilder
        {
            TenantId = TargetTenantId,
            ConnectionId = "connection-target",
            ConcurrencyToken = "token",
            Name = name,
            Strategy = strategy,
            DisplayName = displayName,
            IsSystem = isSystem,
            IsEnabled = isEnabled,
            Options = JsonElement.Parse(optionsJson),
            Settings = JsonElement.Parse(settingsJson),
            Secrets = secrets ?? [],
        }.Build();

    private static PromotedSettings CreatePromotedSettings(
        string documentJson,
        List<string>? unsetSettingNames = null,
        List<string>? refusedSettingNames = null
    ) =>
        new()
        {
            Document = JsonElement.Parse(documentJson),
            UnsetSettingNames = unsetSettingNames ?? [],
            RefusedSettingNames = refusedSettingNames ?? [],
        };

    private void SetupTarget(string name, PersistedConnection? target) =>
        MockConnectionStore
            .Setup(x => x.GetByNameOrDefaultAsync(name, CancellationToken.None))
            .ReturnsAsync(target)
            .Verifiable();

    private void SetupStrategy(
        string? optionsError = null,
        string? changeError = null,
        bool isChangeChecked = false,
        params string[] credentialOptions
    )
    {
        var strategy = MockStrategy.Object;
        MockStrategyCatalog
            .Setup(x => x.TryGetStrategy(StrategyName, out strategy))
            .Returns(true)
            .Verifiable();
        MockStrategy
            .Setup(x => x.ValidateOptions(It.IsAny<JsonElement>(), MockTenantSettings.Object))
            .Returns(optionsError)
            .Verifiable();
        MockStrategy.Setup(x => x.CredentialOptions).Returns(credentialOptions).Verifiable();
        if (isChangeChecked)
        {
            MockStrategy
                .Setup(x =>
                    x.ValidateOptionsChange(
                        It.IsAny<JsonElement>(),
                        It.IsAny<JsonElement>(),
                        It.IsAny<bool>()
                    )
                )
                .Returns(changeError)
                .Verifiable();
        }
    }

    private void SetupCompose(
        TenantConfigurationConnection source,
        PersistedConnection? target,
        PromotedSettings promoted
    ) =>
        MockPromotedSettingsComposer
            .Setup(x =>
                x.Compose(
                    It.Is<JsonElement>(value => JsonElement.DeepEquals(value, source.Settings)),
                    It.Is<JsonElement?>(value =>
                        target == null
                            ? !value.HasValue
                            : value.HasValue
                                && JsonElement.DeepEquals(value.Value, target.Settings.Value)
                    ),
                    It.Is<JsonElement?>(value => !value.HasValue)
                )
            )
            .Returns(promoted)
            .Verifiable();

    private void SetupValidate(
        TenantPromotionContext context,
        PromotedSettings promoted,
        params SettingError[] errors
    ) =>
        MockSettingSerializer
            .Setup(x =>
                x.ValidateSettings(
                    It.Is<JsonElement>(document =>
                        JsonElement.DeepEquals(document, promoted.Document)
                    ),
                    OpenIdSettingScopes.Connection,
                    context.JsonSerializerOptions
                )
            )
            .Returns(errors)
            .Verifiable();

    private void SetupMint() =>
        MockCryptoService
            .Setup(x => x.GenerateKey(It.IsAny<int>(), It.IsAny<BinaryTextFormat>()))
            .Returns(MintedId)
            .Verifiable();

    // The strategy of these tests presents a credential that belongs to its issuer and its client.
    private const string SourceOptions =
        """{"issuer":"https://dev.example.test","client_id":"dev-client","scopes":["openid","email"]}""";

    private const string TargetOptions =
        """{"issuer":"https://prod.example.test","client_id":"prod-client","scopes":["openid"]}""";

    private const string PromotedOptions =
        """{"issuer":"https://prod.example.test","client_id":"prod-client","scopes":["openid","email"]}""";

    private static PersistedSecret CreateCredential() =>
        new PersistedSecretBuilder { SecretId = "credential-1" }.Build();

    private TenantPromotionContext SetupCredentialPromotion(
        TenantConfigurationConnection source,
        PersistedConnection? target
    )
    {
        SetupStores();
        SetupScopes();
        var context = CreateContext();
        var promoted = CreatePromotedSettings("{}");
        SourceDocument.Connections.Add(source);
        SetupTarget("Corp", target);
        SetupStrategy(
            isChangeChecked: target is not null,
            credentialOptions: ["issuer", "client_id"]
        );
        SetupCompose(source, target, promoted);
        SetupValidate(context, promoted);
        return context;
    }

    #region Order Property Tests

    [Fact]
    public void Order_Always_IsTheConnectionsOrder()
    {
        Assert.Equal(TenantPromotionOrders.Connections, CreateContributor().Order);
        Assert.True(TenantPromotionOrders.Connections > TenantPromotionOrders.TenantSettings);
        Assert.True(TenantPromotionOrders.Connections < TenantPromotionOrders.ResourceServers);
    }

    #endregion

    #region PlanAsync Tests

    [Fact]
    public async Task PlanAsync_WhenTheTargetLacksTheName_RecordsACreatedChange()
    {
        SetupStores();
        SetupScopes();
        var context = CreateContext();
        var source = CreateSource();
        var promoted = CreatePromotedSettings("{}");
        SourceDocument.Connections.Add(source);
        SetupTarget("Corp", null);
        SetupStrategy();
        SetupCompose(source, null, promoted);
        SetupValidate(context, promoted);

        await CreateContributor().PlanAsync(context, CancellationToken.None);

        var change = Assert.Single(context.Changes);
        Assert.Equal(ManagementResourceTypes.Connection, change.ResourceType);
        Assert.Equal("Corp", change.ResourceId);
        Assert.Equal(TenantPromotionActions.Created, change.Action);
        Assert.Empty(context.Errors);
    }

    [Fact]
    public async Task PlanAsync_WhenTheTargetMatches_RecordsAnUnchangedChange()
    {
        SetupStores();
        SetupScopes();
        var context = CreateContext();
        var source = CreateSource();
        var target = CreateTarget();
        var promoted = CreatePromotedSettings("{}");
        SourceDocument.Connections.Add(source);
        SetupTarget("Corp", target);
        SetupStrategy(isChangeChecked: true);
        SetupCompose(source, target, promoted);
        SetupValidate(context, promoted);

        await CreateContributor().PlanAsync(context, CancellationToken.None);

        var change = Assert.Single(context.Changes);
        Assert.Equal(TenantPromotionActions.Unchanged, change.Action);
        Assert.Empty(context.Errors);
        Assert.Empty(context.ChangedLimits);
    }

    [Fact]
    public async Task PlanAsync_WhenTheTargetDiffers_RecordsAnUpdatedChangeAndItsChangedLimits()
    {
        SetupStores();
        SetupScopes();
        var context = CreateContext();
        var source = CreateSource(displayName: "New", settingsJson: """{"a":1}""");
        var target = CreateTarget(displayName: "Old", settingsJson: """{"a":0}""");
        var promoted = CreatePromotedSettings("""{"a":1}""");
        SourceDocument.Connections.Add(source);
        SetupTarget("Corp", target);
        SetupStrategy(isChangeChecked: true);
        SetupCompose(source, target, promoted);
        SetupValidate(context, promoted);
        MockSettingSerializer
            .Setup(x =>
                x.GetChangedLimits(
                    It.Is<JsonElement>(current =>
                        JsonElement.DeepEquals(current, target.Settings.Value)
                    ),
                    It.Is<JsonElement>(replacement =>
                        JsonElement.DeepEquals(replacement, promoted.Document)
                    )
                )
            )
            .Returns(["password_min_length"])
            .Verifiable();

        await CreateContributor().PlanAsync(context, CancellationToken.None);

        var change = Assert.Single(context.Changes);
        Assert.Equal(TenantPromotionActions.Updated, change.Action);
        var limit = Assert.Single(context.ChangedLimits);
        Assert.Equal(["password_min_length"], limit.SettingNames);
    }

    [Fact]
    public async Task PlanAsync_WhenTheStrategyDiffers_AddsAnErrorNamingTheConnection()
    {
        SetupStores();
        SetupScopes();
        var context = CreateContext();
        var source = CreateSource();
        var target = CreateTarget(strategy: "other");
        var promoted = CreatePromotedSettings("{}");
        SourceDocument.Connections.Add(source);
        SetupTarget("Corp", target);
        SetupCompose(source, target, promoted);
        SetupValidate(context, promoted);

        await CreateContributor().PlanAsync(context, CancellationToken.None);

        var error = Assert.Single(context.Errors);
        Assert.Equal(ManagementResourceTypes.Connection, error.ResourceType);
        Assert.Equal("Corp", error.ResourceId);
        Assert.Contains("strategy", error.Detail);
    }

    [Fact]
    public async Task PlanAsync_WhenTheTenantSettingsCannotBeResolved_AddsAnErrorForTheConnection()
    {
        TenantSettingsError = new JsonException("The document is unreadable.");
        SetupStores();
        SetupScopes();
        var context = CreateContext();
        var source = CreateSource();
        var promoted = CreatePromotedSettings("{}");
        SourceDocument.Connections.Add(source);
        SetupTarget("Corp", null);
        var strategy = MockStrategy.Object;
        MockStrategyCatalog
            .Setup(x => x.TryGetStrategy(StrategyName, out strategy))
            .Returns(true)
            .Verifiable();
        MockStrategy.Setup(x => x.CredentialOptions).Returns([]).Verifiable();
        SetupCompose(source, null, promoted);
        SetupValidate(context, promoted);

        await CreateContributor().PlanAsync(context, CancellationToken.None);

        var error = Assert.Single(context.Errors);
        Assert.Equal("Corp", error.ResourceId);
        Assert.Contains("The document is unreadable.", error.Detail);
        // The plan lists the connection it would create, and the error keeps the promoter from applying the plan.
        var change = Assert.Single(context.Changes);
        Assert.Equal("Corp", change.ResourceId);
        Assert.Equal(TenantPromotionActions.Created, change.Action);
        Assert.Empty(context.AuditEvents);
    }

    // The management route group's filter answers the exception with 409, so the contributor lets it through.
    [Fact]
    public async Task PlanAsync_WhenTheTeamSettingsCannotBeRead_LetsTheFailureThrough()
    {
        var failure = new UnreadableSettingsException(
            OpenIdSettingScopes.Team,
            TeamId,
            new JsonException("The document is unreadable.")
        );
        MockEffectiveSettingsResolver
            .Setup(x => x.ResolveTeamAsync(TeamId, CancellationToken.None))
            .ThrowsAsync(failure)
            .Verifiable();
        SetupStores();
        SourceDocument.Connections.Add(CreateSource());
        var context = CreateContext();

        var exception = await Assert.ThrowsAsync<UnreadableSettingsException>(async () =>
            await CreateContributor().PlanAsync(context, CancellationToken.None)
        );

        Assert.Same(failure, exception);
    }

    [Fact]
    public async Task PlanAsync_WhenTheSourceHasNoConnections_RecordsNothing()
    {
        SetupStores();
        var context = CreateContext();

        await CreateContributor().PlanAsync(context, CancellationToken.None);

        Assert.Empty(context.Changes);
        Assert.Empty(context.Errors);
    }

    [Fact]
    public async Task PlanAsync_WhenTheStrategyIsNotRegistered_AddsAnError()
    {
        SetupStores();
        SetupScopes();
        var context = CreateContext();
        var source = CreateSource();
        var promoted = CreatePromotedSettings("{}");
        SourceDocument.Connections.Add(source);
        SetupTarget("Corp", null);
        IConnectionStrategy? missing = null;
        MockStrategyCatalog
            .Setup(x => x.TryGetStrategy(StrategyName, out missing))
            .Returns(false)
            .Verifiable();
        SetupCompose(source, null, promoted);
        SetupValidate(context, promoted);

        await CreateContributor().PlanAsync(context, CancellationToken.None);

        var error = Assert.Single(context.Errors);
        Assert.Equal("Corp", error.ResourceId);
        Assert.Contains("not registered", error.Detail);
    }

    [Fact]
    public async Task PlanAsync_WhenTheStrategyRefusesTheOptions_AddsAnError()
    {
        SetupStores();
        SetupScopes();
        var context = CreateContext();
        var source = CreateSource();
        var promoted = CreatePromotedSettings("{}");
        SourceDocument.Connections.Add(source);
        SetupTarget("Corp", null);
        SetupStrategy(optionsError: "The store is unknown.");
        SetupCompose(source, null, promoted);
        SetupValidate(context, promoted);

        await CreateContributor().PlanAsync(context, CancellationToken.None);

        var error = Assert.Single(context.Errors);
        Assert.Equal("Corp", error.ResourceId);
        Assert.Contains("The store is unknown.", error.Detail);
    }

    [Fact]
    public async Task PlanAsync_WhenTheStrategyRefusesTheOptionsChange_AddsAnError()
    {
        SetupStores();
        SetupScopes();
        var context = CreateContext();
        var source = CreateSource(optionsJson: """{"store":"other"}""");
        var target = CreateTarget();
        var promoted = CreatePromotedSettings("{}");
        SourceDocument.Connections.Add(source);
        SetupTarget("Corp", target);
        SetupStrategy(changeError: "The store cannot change.", isChangeChecked: true);
        SetupCompose(source, target, promoted);
        SetupValidate(context, promoted);

        await CreateContributor().PlanAsync(context, CancellationToken.None);

        var error = Assert.Single(context.Errors);
        Assert.Contains("The store cannot change.", error.Detail);
    }

    [Theory]
    [InlineData("-bad", "Corporate", "connection name")]
    [InlineData("Corp", "", "display name")]
    [InlineData("Corp", "   ", "display name")]
    [InlineData("Corp", "bad\nname", "display name")]
    public async Task PlanAsync_WhenTheNameOrDisplayNameBreaksItsRule_AddsAnErrorAndWritesNothing(
        string name,
        string displayName,
        string expectedText
    )
    {
        SetupStores();
        SetupScopes();
        var context = CreateContext();
        var source = CreateSource(name: name, displayName: displayName);
        var promoted = CreatePromotedSettings("{}");
        SourceDocument.Connections.Add(source);
        SetupTarget(name, null);
        SetupStrategy();
        SetupCompose(source, null, promoted);
        SetupValidate(context, promoted);

        await CreateContributor().PlanAsync(context, CancellationToken.None);

        var error = Assert.Single(context.Errors);
        Assert.Equal(name, error.ResourceId);
        Assert.Contains(expectedText, error.Detail);
        Assert.Empty(context.AuditEvents);
    }

    [Fact]
    public async Task PlanAsync_WhenASecondConnectionRepeatsAName_AddsAnErrorNamingIt()
    {
        SetupStores();
        SetupScopes();
        var context = CreateContext();
        var first = CreateSource(name: "Corp");
        var second = CreateSource(name: "corp");
        var promoted = CreatePromotedSettings("{}");
        SourceDocument.Connections.Add(first);
        SourceDocument.Connections.Add(second);
        SetupTarget("Corp", null);
        SetupTarget("corp", null);
        SetupStrategy();
        SetupCompose(first, null, promoted);
        SetupValidate(context, promoted);

        await CreateContributor().PlanAsync(context, CancellationToken.None);

        var error = Assert.Single(context.Errors);
        Assert.Equal("corp", error.ResourceId);
        Assert.Contains("more than once", error.Detail);
        Assert.Empty(context.AuditEvents);
    }

    [Fact]
    public async Task PlanAsync_WhenTheSettingsHaveUnsetAndRefusedNamesAndErrors_RecordsThem()
    {
        SetupStores();
        SetupScopes();
        var context = CreateContext();
        var source = CreateSource();
        var promoted = CreatePromotedSettings(
            "{}",
            unsetSettingNames: ["environment_setting"],
            refusedSettingNames: ["refused_setting"]
        );
        SourceDocument.Connections.Add(source);
        SetupTarget("Corp", null);
        SetupStrategy();
        SetupCompose(source, null, promoted);
        SetupValidate(context, promoted, new SettingError("a", "The value of 'a' is invalid."));

        await CreateContributor().PlanAsync(context, CancellationToken.None);

        Assert.Equal(2, context.Errors.Count);
        var note = Assert.Single(context.Notes);
        Assert.Equal(TenantPromotionNoteCodes.EnvironmentSettingUnset, note.Code);
        Assert.Equal("environment_setting", note.SettingName);
        Assert.Equal("Corp", note.ResourceId);
    }

    [Fact]
    public async Task PlanAsync_WhenACreatedConnectionNeedsACredential_NotesIt()
    {
        var context = SetupCredentialPromotion(
            CreateSource(optionsJson: SourceOptions),
            target: null
        );

        await CreateContributor().PlanAsync(context, CancellationToken.None);

        Assert.Equal(TenantPromotionActions.Created, Assert.Single(context.Changes).Action);
        var note = Assert.Single(context.Notes);
        Assert.Equal(TenantPromotionNoteCodes.CredentialRequired, note.Code);
        Assert.Equal(ManagementResourceTypes.Connection, note.ResourceType);
        Assert.Equal("Corp", note.ResourceId);
    }

    [Fact]
    public async Task PlanAsync_WhenTheCreatedConnectionAwaitsItsCredential_IsUnchangedAndNotedAgain()
    {
        var context = SetupCredentialPromotion(
            CreateSource(optionsJson: SourceOptions),
            CreateTarget(isEnabled: false, optionsJson: SourceOptions)
        );

        await CreateContributor().PlanAsync(context, CancellationToken.None);

        Assert.Equal(TenantPromotionActions.Unchanged, Assert.Single(context.Changes).Action);
        Assert.Equal(
            TenantPromotionNoteCodes.CredentialRequired,
            Assert.Single(context.Notes).Code
        );
    }

    [Fact]
    public async Task PlanAsync_WhenTheEnabledTargetHoldsNoCredential_NotesIt()
    {
        var context = SetupCredentialPromotion(
            CreateSource(optionsJson: SourceOptions),
            CreateTarget(isEnabled: true, optionsJson: TargetOptions)
        );

        await CreateContributor().PlanAsync(context, CancellationToken.None);

        Assert.Equal(
            TenantPromotionNoteCodes.CredentialRequired,
            Assert.Single(context.Notes).Code
        );
    }

    [Fact]
    public async Task PlanAsync_WhenOnlyTheRegistrationsDiffer_RecordsAnUnchangedChangeWithoutANote()
    {
        var context = SetupCredentialPromotion(
            CreateSource(optionsJson: SourceOptions),
            CreateTarget(optionsJson: PromotedOptions, secrets: [CreateCredential()])
        );

        await CreateContributor().PlanAsync(context, CancellationToken.None);

        Assert.Equal(TenantPromotionActions.Unchanged, Assert.Single(context.Changes).Action);
        Assert.Empty(context.Notes);
    }

    #endregion

    #region ApplyAsync Tests

    [Fact]
    public async Task ApplyAsync_WhenTheTargetLacksTheName_AddsItWithAMintedIdAndStagesACreatedEvent()
    {
        SetupStores();
        SetupScopes();
        SetupMint();
        var context = CreateContext();
        var source = CreateSource(isEnabled: false, settingsJson: """{"a":1}""");
        var promoted = CreatePromotedSettings("""{"a":1}""");
        SourceDocument.Connections.Add(source);
        SetupTarget("Corp", null);
        SetupStrategy();
        SetupCompose(source, null, promoted);
        SetupValidate(context, promoted);
        PersistedConnection? added = null;
        MockConnectionStore
            .Setup(x => x.AddAsync(It.IsAny<PersistedConnection>(), CancellationToken.None))
            .Callback<PersistedConnection, CancellationToken>((item, _) => added = item)
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await CreateContributor().ApplyAsync(context, CancellationToken.None);

        Assert.NotNull(added);
        Assert.Equal(TargetTenantId, added.TenantId);
        Assert.Equal(MintedId, added.ConnectionId);
        Assert.Equal("Corp", added.Name);
        Assert.Equal(StrategyName, added.Strategy);
        Assert.Equal("Corporate", added.DisplayName);
        Assert.False(added.IsSystem);
        Assert.False(added.IsEnabled);
        Assert.Equal("""{"store":"default"}""", added.Options.GetRawText());
        Assert.Equal(TargetTenantId, added.Settings.TenantId);
        Assert.Equal(MintedId, added.Settings.ConnectionId);
        Assert.True(JsonElement.DeepEquals(promoted.Document, added.Settings.Value));
        var auditEvent = Assert.IsType<ConnectionChangedAuditEvent>(
            Assert.Single(context.AuditEvents)
        );
        Assert.Equal(TargetTenantId, auditEvent.TenantId);
        Assert.Equal(MintedId, auditEvent.ResourceId);
        Assert.Equal(ResourceChangeTypes.Created, auditEvent.ChangeType);
    }

    [Fact]
    public async Task ApplyAsync_WhenTheTargetDiffers_UpdatesItAndStagesAnUpdatedEvent()
    {
        SetupStores();
        SetupScopes();
        var context = CreateContext();
        var source = CreateSource(
            displayName: "New",
            isEnabled: false,
            settingsJson: """{"a":1}"""
        );
        var target = CreateTarget(displayName: "Old", settingsJson: """{"a":0}""", isSystem: true);
        var promoted = CreatePromotedSettings("""{"a":1}""");
        SourceDocument.Connections.Add(source);
        SetupTarget("Corp", target);
        SetupStrategy(isChangeChecked: true);
        SetupCompose(source, target, promoted);
        SetupValidate(context, promoted);
        MockConnectionStore
            .Setup(x =>
                x.UpdateAsync(
                    It.Is<PersistedConnection>(item =>
                        ReferenceEquals(item, target)
                        && item.IsSystem
                        && item.DisplayName == "New"
                        && !item.IsEnabled
                    ),
                    CancellationToken.None
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        MockConnectionStore
            .Setup(x =>
                x.UpdateSettingsAsync(
                    It.Is<PersistedConnectionSettings>(item =>
                        ReferenceEquals(item, target.Settings)
                        && JsonElement.DeepEquals(item.Value, promoted.Document)
                    ),
                    CancellationToken.None
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await CreateContributor().ApplyAsync(context, CancellationToken.None);

        var auditEvent = Assert.IsType<ConnectionChangedAuditEvent>(
            Assert.Single(context.AuditEvents)
        );
        Assert.Equal("connection-target", auditEvent.ResourceId);
        Assert.Equal(ResourceChangeTypes.Updated, auditEvent.ChangeType);
        var resourceValues = Assert.NotNull(auditEvent.ResourceValues);
        var hasDependents = resourceValues.GetProperty("hasDependents");
        Assert.Equal(JsonValueKind.False, hasDependents.ValueKind);
    }

    [Fact]
    public async Task ApplyAsync_WhenTheUpdatedTargetHoldsDependents_StagesAnUpdatedEventWithHasDependents()
    {
        SetupStores();
        SetupScopes();
        var context = CreateContext();
        var source = CreateSource(
            displayName: "New",
            isEnabled: false,
            settingsJson: """{"a":1}"""
        );
        var target = CreateTarget(displayName: "Old", settingsJson: """{"a":0}""", isSystem: true);
        var promoted = CreatePromotedSettings("""{"a":1}""");
        var mockDependentSource = MockRepository.Create<IConnectionDependentSource>();
        mockDependentSource
            .Setup(x =>
                x.HasDependentsAsync(MockStoreManager.Object, target, CancellationToken.None)
            )
            .ReturnsAsync(true)
            .Verifiable();
        SourceDocument.Connections.Add(source);
        SetupTarget("Corp", target);
        SetupStrategy(isChangeChecked: true);
        SetupCompose(source, target, promoted);
        SetupValidate(context, promoted);
        MockConnectionStore
            .Setup(x => x.UpdateAsync(target, CancellationToken.None))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        MockConnectionStore
            .Setup(x => x.UpdateSettingsAsync(target.Settings, CancellationToken.None))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await CreateContributor([mockDependentSource.Object])
            .ApplyAsync(context, CancellationToken.None);

        var auditEvent = Assert.IsType<ConnectionChangedAuditEvent>(
            Assert.Single(context.AuditEvents)
        );
        Assert.Equal(ResourceChangeTypes.Updated, auditEvent.ChangeType);
        var resourceValues = Assert.NotNull(auditEvent.ResourceValues);
        var hasDependents = resourceValues.GetProperty("hasDependents");
        Assert.Equal(JsonValueKind.True, hasDependents.ValueKind);
    }

    [Fact]
    public async Task ApplyAsync_WhenTheTargetMatches_WritesNothing()
    {
        SetupStores();
        SetupScopes();
        var context = CreateContext();
        var source = CreateSource();
        var target = CreateTarget();
        var promoted = CreatePromotedSettings("{}");
        SourceDocument.Connections.Add(source);
        SetupTarget("Corp", target);
        SetupStrategy(isChangeChecked: true);
        SetupCompose(source, target, promoted);
        SetupValidate(context, promoted);

        await CreateContributor().ApplyAsync(context, CancellationToken.None);

        Assert.Empty(context.AuditEvents);
    }

    [Fact]
    public async Task ApplyAsync_WhenACreatedConnectionNeedsACredential_AddsItDisabledWithoutOne()
    {
        var context = SetupCredentialPromotion(
            CreateSource(optionsJson: SourceOptions),
            target: null
        );
        SetupMint();
        PersistedConnection? added = null;
        MockConnectionStore
            .Setup(x => x.AddAsync(It.IsAny<PersistedConnection>(), CancellationToken.None))
            .Callback<PersistedConnection, CancellationToken>((item, _) => added = item)
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await CreateContributor().ApplyAsync(context, CancellationToken.None);

        Assert.NotNull(added);
        Assert.False(added.IsEnabled);
        Assert.Empty(added.Secrets.Value);
        Assert.True(JsonElement.DeepEquals(JsonElement.Parse(SourceOptions), added.Options));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task ApplyAsync_WhenTheTargetHoldsACredential_KeepsItsRegistrationAndCopiesTheRest(
        bool isTargetEnabled,
        bool isSourceEnabled
    )
    {
        var target = CreateTarget(
            isEnabled: isTargetEnabled,
            optionsJson: TargetOptions,
            secrets: [CreateCredential()]
        );
        var context = SetupCredentialPromotion(
            CreateSource(isEnabled: isSourceEnabled, optionsJson: SourceOptions),
            target
        );
        PersistedConnection? updated = null;
        MockConnectionStore
            .Setup(x => x.UpdateAsync(It.IsAny<PersistedConnection>(), CancellationToken.None))
            .Callback<PersistedConnection, CancellationToken>((item, _) => updated = item)
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await CreateContributor().ApplyAsync(context, CancellationToken.None);

        Assert.NotNull(updated);
        Assert.True(JsonElement.DeepEquals(JsonElement.Parse(PromotedOptions), updated.Options));
        Assert.Equal(isSourceEnabled, updated.IsEnabled);
        Assert.Equal("credential-1", Assert.Single(updated.Secrets.Value).SecretId);
    }

    [Fact]
    public async Task ApplyAsync_WhenTheEnabledTargetHoldsNoCredential_LeavesItEnabled()
    {
        var target = CreateTarget(isEnabled: true, optionsJson: TargetOptions);
        var context = SetupCredentialPromotion(CreateSource(optionsJson: SourceOptions), target);
        MockConnectionStore
            .Setup(x => x.UpdateAsync(target, CancellationToken.None))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await CreateContributor().ApplyAsync(context, CancellationToken.None);

        Assert.True(target.IsEnabled);
    }

    [Fact]
    public async Task ApplyAsync_WhenTheTargetLacksAMemberOfTheRegistration_LeavesItOut()
    {
        var target = CreateTarget(
            optionsJson: """{"issuer":"https://prod.example.test"}""",
            secrets: [CreateCredential()]
        );
        var context = SetupCredentialPromotion(CreateSource(optionsJson: SourceOptions), target);
        MockConnectionStore
            .Setup(x => x.UpdateAsync(target, CancellationToken.None))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await CreateContributor().ApplyAsync(context, CancellationToken.None);

        Assert.False(target.Options.TryGetProperty("client_id", out _));
    }

    #endregion
}
