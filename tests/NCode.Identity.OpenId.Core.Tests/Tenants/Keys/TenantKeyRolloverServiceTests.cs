// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Coordination;
using NCode.Identity.Coordination;
using NCode.Identity.Events;
using NCode.Identity.Events.Audit;
using NCode.Identity.OpenId.Core.Tests;
using NCode.Identity.OpenId.Core.Tests.Coordination;
using NCode.Identity.OpenId.Logging;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.OpenId.Persistence.Tenants;
using NCode.Identity.OpenId.Platform;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.OpenId.Tenants.Keys;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Secrets.Persistence;
using NCode.Identity.Secrets.Persistence.DataContracts;
using NCode.Identity.Settings;
using NCode.Mediator;
using NCode.Secrets;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tenants.Keys;

public sealed class TenantKeyRolloverServiceTests : BaseTests, IAsyncLifetime
{
    private const string FirstTenantId = "acme";
    private const string SecondTenantId = "globex";
    private const string TeamId = "team-a";
    private const string OtherTeamId = "team-b";
    private const string DisabledTeamId = "team-off";
    private const string ChildTeamId = "acme-web";
    private static DateTimeOffset Now { get; } = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
    private static TimeSpan Interval { get; } = TimeSpan.FromHours(1);
    private static TimeSpan WaitTimeout { get; } = TimeSpan.FromSeconds(5);

    private OpenIdOptions OpenIdOptions { get; } = new();
    private Mock<IMaterializedPlatformAccessor> MockPlatformAccessor { get; }
    private Mock<OpenIdPlatform> MockPlatform { get; }
    private Mock<ITenantKeyPolicy> MockPolicy { get; }
    private Mock<ITenantKeyRolloverPlanner> MockPlanner { get; }
    private Mock<ITenantKeyRollover> MockRollover { get; }
    private Mock<ITenantKeyCustodyGuard> MockCustodyGuard { get; }
    private Mock<IEffectiveSettingsResolver> MockEffectiveSettingsResolver { get; }
    private Mock<IStoreManagerFactory> MockStoreManagerFactory { get; }
    private Mock<IStoreManager> MockStoreManager { get; }
    private Mock<IAmbientTenantAccessor> MockAmbientTenantAccessor { get; }
    private Mock<ITenantStore> MockTenantStore { get; }
    private Mock<IResourceServerStore> MockResourceServerStore { get; }
    private Mock<ITeamStore> MockTeamStore { get; }
    private Mock<IClaimService> MockClaimService { get; }
    private IOptions<CoordinationHostOptions> HostOptions { get; } =
        SingleNodeCoordination.CreateHostOptions();
    private Mock<IEventPublisher> MockEventPublisher { get; }
    private Mock<IRemoteSecretDestroyer> MockRemoteSecretDestroyer { get; }
    private Mock<IMediator> MockMediator { get; }
    private IReadOnlySettingCollection TeamSettings { get; }
    private ServiceProvider ServiceProvider { get; }
    private FakeTimeProvider TimeProvider { get; } = new(Now);
    private FakeLogger<TenantKeyRolloverService> Logger { get; } = new();
    private TenantKeyRolloverService Service { get; }

    public TenantKeyRolloverServiceTests()
    {
        OpenIdOptions.Tenant.KeyRollover.Interval = Interval;
        MockPlatformAccessor = CreateStrictMock<IMaterializedPlatformAccessor>();
        MockPlatform = CreateStrictMock<OpenIdPlatform>();
        MockPolicy = CreateStrictMock<ITenantKeyPolicy>();
        MockPlanner = CreateStrictMock<ITenantKeyRolloverPlanner>();
        MockRollover = CreateStrictMock<ITenantKeyRollover>();
        MockCustodyGuard = CreateStrictMock<ITenantKeyCustodyGuard>();

        // A tenant the cell holds, may change its keys.
        MockCustodyGuard
            .Setup(x => x.MayChangeKeysAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        MockEffectiveSettingsResolver = CreateStrictMock<IEffectiveSettingsResolver>();
        MockStoreManagerFactory = CreateStrictMock<IStoreManagerFactory>();
        MockStoreManager = CreateStrictMock<IStoreManager>();
        MockAmbientTenantAccessor = CreateStrictMock<IAmbientTenantAccessor>();

        // A pass that claims the window rolls over in an unscoped scope.
        MockAmbientTenantAccessor
            .Setup(x => x.BeginUnscoped("tenant key rollover"))
            .Returns(Mock.Of<IDisposable>());

        // A tenant whose resource servers the pass reads is scoped to it.
        MockAmbientTenantAccessor
            .Setup(x => x.BeginScope(It.IsAny<string>()))
            .Returns(Mock.Of<IDisposable>())
            .Verifiable(Times.AtMost(int.MaxValue));
        MockTenantStore = CreateStrictMock<ITenantStore>();
        MockResourceServerStore = CreateStrictMock<IResourceServerStore>();
        MockTeamStore = CreateStrictMock<ITeamStore>();
        MockClaimService = CreateStrictMock<IClaimService>();
        MockEventPublisher = CreateStrictMock<IEventPublisher>();
        MockRemoteSecretDestroyer = CreateStrictMock<IRemoteSecretDestroyer>();
        MockMediator = CreateStrictMock<IMediator>();
        TeamSettings = CreateStrictMock<IReadOnlySettingCollection>().Object;

        ServiceProvider = new ServiceCollection()
            .AddScoped(_ => MockMediator.Object)
            .BuildServiceProvider();

        Service = CreateService(TimeProvider, MockClaimService.Object);
    }

    private TenantKeyRolloverService CreateService(
        TimeProvider timeProvider,
        IClaimService claimService
    ) =>
        new(
            MockPlatformAccessor.Object,
            Options.Create(OpenIdOptions),
            MockPolicy.Object,
            MockPlanner.Object,
            MockRollover.Object,
            MockCustodyGuard.Object,
            MockEffectiveSettingsResolver.Object,
            MockStoreManagerFactory.Object,
            MockAmbientTenantAccessor.Object,
            claimService,
            HostOptions,
            MockEventPublisher.Object,
            MockRemoteSecretDestroyer.Object,
            ServiceProvider.GetRequiredService<IServiceScopeFactory>(),
            timeProvider,
            Logger
        );

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Service.Dispose();
        }

        base.Dispose(disposing);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await ServiceProvider.DisposeAsync();
    }

    private OpenIdTenantKeyProvisioningOptions KeyProvisioning =>
        OpenIdOptions.Tenant.KeyProvisioning;

    #region RollOverAsync Tests

    [Fact]
    public async Task RollOverAsync_WhenATenantsPlanChangesKeys_AppliesItInItsOwnUnitOfWorkAndAnnouncesTheTenant()
    {
        SetupNoKeysDestroyed();
        SetupSpecifications();
        SetupClaim(claimed: true);
        SetupTeam();
        SetupStoreManager();

        // Two pages, so the pass follows the cursor rather than stopping after the first page.
        SetupTenantPage(cursor: null, nextCursor: "next", FirstTenantId);
        SetupTenantPage(cursor: "next", nextCursor: null, SecondTenantId);

        // The first tenant's plan changes a key; the second's is empty, so it is neither saved nor announced.
        var first = CreateSecret("first");
        var second = CreateSecret("second");
        SetupTenantSettings(FirstTenantId);
        SetupSecrets(FirstTenantId, [first]);
        var plan = SetupPlan([first], empty: false);
        SetupApply(FirstTenantId, [first], plan);
        SetupSave();
        SetupAnnouncement(FirstTenantId);
        SetupTenantSettings(SecondTenantId);
        SetupSecrets(SecondTenantId, [second]);
        SetupPlan([second], empty: true);

        await Service.RollOverAsync(CancellationToken.None);

        MockAmbientTenantAccessor.Verify(x => x.BeginUnscoped("tenant key rollover"), Times.Once);
    }

    [Fact]
    public async Task RollOverAsync_WhenATenantsChangeIsCommitted_PublishesItsAuditEventsAfterTheSave()
    {
        SetupNoKeysDestroyed();
        SetupSpecifications();
        SetupClaim(claimed: true);
        SetupTeam();
        SetupStoreManager();
        SetupTenantPage(cursor: null, nextCursor: null, FirstTenantId);

        var first = CreateSecret("first");
        SetupTenantSettings(FirstTenantId);
        SetupSecrets(FirstTenantId, [first]);
        var plan = SetupPlan([first], empty: false);
        var auditEvent = CreateAuditEvent("first");
        SetupApply(FirstTenantId, [first], plan, auditEvent);
        var saved = false;
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                saved = true;
                return ValueTask.CompletedTask;
            })
            .Verifiable();
        MockEventPublisher
            .Setup(x => x.PublishAsync(auditEvent, It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                Assert.True(
                    saved,
                    "The audit event was published before the change was committed."
                );
                return ValueTask.CompletedTask;
            })
            .Verifiable(Times.Once);
        SetupAnnouncement(FirstTenantId);

        await Service.RollOverAsync(CancellationToken.None);
    }

    [Fact]
    public async Task RollOverAsync_OnTwoNodes_RunsOncePerWindow()
    {
        // The nodes share one claim primitive: the second finds the first's window claimed and runs in the next window.
        // The page is read exactly once per pass that claims its window.
        await using var coordination = SingleNodeCoordination.CreateServiceProvider(TimeProvider);
        var claimService = coordination.GetRequiredService<IClaimService>();
        using var first = CreateService(TimeProvider, claimService);
        using var second = CreateService(TimeProvider, claimService);
        SetupSpecifications();
        SetupTeam();
        SetupStoreManager();
        MockTenantStore
            .Setup(x =>
                x.GetSettingsPageAsync(
                    TeamId,
                    It.IsAny<PageRequest>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new PagedResult<PersistedTenantSettings> { Items = [], NextCursor = null }
            )
            .Verifiable(Times.Exactly(2));

        await first.RollOverAsync(CancellationToken.None);
        await second.RollOverAsync(CancellationToken.None);
        TimeProvider.Advance(Interval);
        await second.RollOverAsync(CancellationToken.None);
    }

    [Fact]
    public async Task RollOverAsync_WhenATenantsChangeIsCommitted_PublishesAndAnnouncesOnATokenOfTheirOwn()
    {
        // The change is committed, so neither the publishing nor the announcement runs on the pass's token: a host that
        // stops after the commit cannot leave the change unrecorded or unannounced.
        SetupNoKeysDestroyed();
        using var stopping = new CancellationTokenSource();
        SetupSpecifications();
        SetupClaim(claimed: true);
        SetupTeam();
        SetupStoreManager();
        SetupTenantPage(cursor: null, nextCursor: null, FirstTenantId);

        var first = CreateSecret("first");
        SetupTenantSettings(FirstTenantId);
        SetupSecrets(FirstTenantId, [first]);
        var plan = SetupPlan([first], empty: false);
        var auditEvent = CreateAuditEvent("first");
        SetupApply(FirstTenantId, [first], plan, auditEvent);
        SetupSave();
        CancellationToken? publishToken = null;
        MockEventPublisher
            .Setup(x => x.PublishAsync(auditEvent, It.IsAny<CancellationToken>()))
            .Callback((TenantKeyAuditEvent _, CancellationToken token) => publishToken = token)
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Once);
        CancellationToken? announceToken = null;
        MockMediator
            .Setup(x =>
                x.SendAsync(
                    It.Is<TenantChangedCommand>(command =>
                        command.TenantId == FirstTenantId && !command.SettingsChanged
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback((TenantChangedCommand _, CancellationToken token) => announceToken = token)
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await Service.RollOverAsync(stopping.Token);

        Assert.NotNull(publishToken);
        Assert.NotEqual(stopping.Token, publishToken.Value);
        Assert.NotNull(announceToken);
        Assert.NotEqual(stopping.Token, announceToken.Value);
    }

    [Fact]
    public async Task RollOverAsync_WhenPublishingTheAuditEventsFails_StillAnnouncesTheTenantAndContinues()
    {
        // The change is committed whatever the publisher did, so every replica must still evict the tenant, and the
        // next tenant is still rolled over.
        SetupNoKeysDestroyed();
        SetupSpecifications();
        SetupClaim(claimed: true);
        SetupTeam();
        SetupStoreManager();
        SetupTenantPage(cursor: null, nextCursor: null, FirstTenantId, SecondTenantId);

        var first = CreateSecret("first");
        var second = CreateSecret("second");
        SetupTenantSettings(FirstTenantId);
        SetupSecrets(FirstTenantId, [first]);
        var firstPlan = SetupPlan([first], empty: false);
        var firstEvent = CreateAuditEvent("first");
        SetupApply(FirstTenantId, [first], firstPlan, firstEvent);
        MockEventPublisher
            .Setup(x => x.PublishAsync(firstEvent, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("sink unavailable"))
            .Verifiable();
        SetupAnnouncement(FirstTenantId);
        SetupTenantSettings(SecondTenantId);
        SetupSecrets(SecondTenantId, [second]);
        var secondPlan = SetupPlan([second], empty: false);
        SetupApply(SecondTenantId, [second], secondPlan);
        SetupAnnouncement(SecondTenantId);
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Exactly(2));

        await Service.RollOverAsync(CancellationToken.None);
    }

    [Fact]
    public async Task RollOverAsync_WhenATenantsChangeRemovesKeys_DestroysThemAfterTheSaveAndTheAnnouncement()
    {
        // The destroyer is strict for these keys until the change is committed and announced: a key destroyed earlier
        // fails the test.
        SetupSpecifications();
        SetupClaim(claimed: true);
        SetupTeam();
        SetupStoreManager();
        SetupTenantPage(cursor: null, nextCursor: null, FirstTenantId);

        var first = CreateSecret("first");
        var removed = CreateSecret("removed");
        SetupTenantSettings(FirstTenantId);
        SetupSecrets(FirstTenantId, [first]);
        var plan = SetupPlan([first], empty: false);
        var auditEvent = CreateAuditEvent("first");
        SetupApplyRemoving(FirstTenantId, [first], plan, [removed], auditEvent);
        var steps = new List<string>();
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                steps.Add("save");
                return ValueTask.CompletedTask;
            })
            .Verifiable(Times.Once);
        MockEventPublisher
            .Setup(x => x.PublishAsync(auditEvent, It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                steps.Add("publish");
                return ValueTask.CompletedTask;
            })
            .Verifiable(Times.Once);
        MockMediator
            .Setup(x =>
                x.SendAsync(
                    It.Is<TenantChangedCommand>(command =>
                        command.TenantId == FirstTenantId && !command.SettingsChanged
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(() =>
            {
                steps.Add("announce");
                return ValueTask.CompletedTask;
            })
            .Verifiable(Times.Once);
        SetupDestroy([removed], () => steps.Add("destroy"));

        await Service.RollOverAsync(CancellationToken.None);

        Assert.Equal(["save", "publish", "announce", "destroy"], steps);
    }

    [Fact]
    public async Task RollOverAsync_WhenPublishingAndTheAnnouncementFail_StillDestroysTheRemovedKeys()
    {
        SetupSpecifications();
        SetupClaim(claimed: true);
        SetupTeam();
        SetupStoreManager();
        SetupTenantPage(cursor: null, nextCursor: null, FirstTenantId);

        var first = CreateSecret("first");
        var removed = CreateSecret("removed");
        SetupTenantSettings(FirstTenantId);
        SetupSecrets(FirstTenantId, [first]);
        var plan = SetupPlan([first], empty: false);
        var auditEvent = CreateAuditEvent("first");
        SetupApplyRemoving(FirstTenantId, [first], plan, [removed], auditEvent);
        SetupSave();
        MockEventPublisher
            .Setup(x => x.PublishAsync(auditEvent, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("sink unavailable"))
            .Verifiable(Times.Once);
        MockMediator
            .Setup(x =>
                x.SendAsync(
                    It.Is<TenantChangedCommand>(command =>
                        command.TenantId == FirstTenantId && !command.SettingsChanged
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new InvalidOperationException("bus unavailable"))
            .Verifiable(Times.Once);
        SetupDestroy([removed]);

        await Service.RollOverAsync(CancellationToken.None);
    }

    [Fact]
    public async Task RollOverAsync_WhenTheSaveLosesARaceThatRemovedKeys_DestroysNothing()
    {
        // The destroyer is strict for these keys: a key destroyed for a change a lost race discarded fails the test.
        SetupSpecifications();
        SetupClaim(claimed: true);
        SetupTeam();
        SetupStoreManager();
        SetupTenantPage(cursor: null, nextCursor: null, FirstTenantId);

        var first = CreateSecret("first");
        var removed = CreateSecret("removed");
        SetupTenantSettings(FirstTenantId);
        SetupSecrets(FirstTenantId, [first]);
        var plan = SetupPlan([first], empty: false);
        SetupApplyRemoving(FirstTenantId, [first], plan, [removed]);
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new StoreConcurrencyException("lost"))
            .Verifiable(Times.Once);

        await Service.RollOverAsync(CancellationToken.None);
    }

    [Fact]
    public async Task RollOverAsync_WhenTheDirectoryPlacesTheTenantInAnotherCell_LeavesItsKeysUnchanged()
    {
        // Rollover, the destroyer, the publisher and the mediator are strict with no setup: applying the plan, saving,
        // announcing or destroying a key fails the test.
        SetupSpecifications();
        SetupClaim(claimed: true);
        SetupTeam();
        SetupStoreManager();
        SetupTenantPage(cursor: null, nextCursor: null, FirstTenantId);

        var first = CreateSecret("first");
        SetupTenantSettings(FirstTenantId);
        SetupSecrets(FirstTenantId, [first]);
        SetupPlan([first], empty: false);
        MockCustodyGuard
            .Setup(x => x.MayChangeKeysAsync(FirstTenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false)
            .Verifiable(Times.Once); // the tenant's own keys; no resource server is listed to ask about

        await Service.RollOverAsync(CancellationToken.None);
    }

    [Fact]
    public async Task RollOverAsync_WhenAnotherReplicaClaimedTheWindow_ReadsNoTenant()
    {
        // The store is strict with no setup: reading a tenant fails the test.
        SetupSpecifications();
        SetupClaim(claimed: false);

        await Service.RollOverAsync(CancellationToken.None);
    }

    [Fact]
    public async Task RollOverAsync_WhenProvisioningIsDisabled_RollsOverOptedInKeys()
    {
        // The policy is strict with no setup: resolving the specifications fails the test. The planner is given none.
        KeyProvisioning.Enabled = false;
        SetupNoKeysDestroyed();
        SetupClaim(claimed: true);
        SetupTeam();
        SetupStoreManager();
        SetupTenantPage(cursor: null, nextCursor: null, FirstTenantId);

        var first = CreateSecret("first");
        SetupTenantSettings(FirstTenantId);
        SetupSecrets(FirstTenantId, [first]);
        var plan = SetupPlan([first], empty: false, specifications: []);
        SetupApply(FirstTenantId, [first], plan);
        SetupSave();
        SetupAnnouncement(FirstTenantId);

        await Service.RollOverAsync(CancellationToken.None);
    }

    [Fact]
    public async Task RollOverAsync_WhenAResourceServerHoldsAnOptedInKey_AppliesItsPlan()
    {
        SetupNoKeysDestroyed();
        SetupSpecifications();
        SetupClaim(claimed: true);
        SetupTeam();
        SetupStoreManager();
        SetupTenantPage(cursor: null, nextCursor: null, FirstTenantId);

        // The tenant holds no key of its own, so only its resource server changes.
        SetupTenantSettings(FirstTenantId);
        SetupSecrets(FirstTenantId, secrets: null);
        var optedIn = CreateOptedInSecret("api-key");
        var resourceServer = CreateResourceServer("api", isSystem: false, optedIn);
        SetupResourceServerPage(resourceServer);
        SetupResourceServer(resourceServer);
        var plan = SetupPlan(resourceServer.Secrets.Value, empty: false, specifications: []);
        var auditEvent = CreateAuditEvent("api-key");
        MockRollover
            .Setup(x =>
                x.ApplyToResourceServerAsync(
                    MockResourceServerStore.Object,
                    FirstTenantId,
                    "api",
                    resourceServer.Secrets.Value,
                    plan,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new TenantKeyRolloverResult
                {
                    Secrets = [],
                    AuditEvents = [auditEvent],
                    RemovedSecrets = [],
                }
            )
            .Verifiable(Times.Once);
        SetupSave();
        MockEventPublisher
            .Setup(x => x.PublishAsync(auditEvent, It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Once);

        await Service.RollOverAsync(CancellationToken.None);

        MockAmbientTenantAccessor.Verify(x => x.BeginScope(FirstTenantId), Times.Once);
    }

    [Fact]
    public async Task RollOverAsync_WhenAResourceServerFails_RollsOverTheTenantsOtherResourceServers()
    {
        SetupNoKeysDestroyed();
        SetupSpecifications();
        SetupClaim(claimed: true);
        SetupTeam();
        SetupStoreManager();
        SetupTenantPage(cursor: null, nextCursor: null, FirstTenantId);
        SetupTenantSettings(FirstTenantId);
        SetupSecrets(FirstTenantId, secrets: null);
        var failing = CreateResourceServer("api", isSystem: false, CreateOptedInSecret("api-key"));
        var healthy = CreateResourceServer("web", isSystem: false, CreateOptedInSecret("web-key"));
        SetupResourceServerPage(failing, healthy);
        MockResourceServerStore
            .Setup(x => x.GetOrDefaultAsync("api", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("boom"))
            .Verifiable(Times.Once);
        SetupResourceServer(healthy);
        var plan = SetupPlan(healthy.Secrets.Value, empty: false, specifications: []);
        var auditEvent = CreateAuditEvent("web-key");
        MockRollover
            .Setup(x =>
                x.ApplyToResourceServerAsync(
                    MockResourceServerStore.Object,
                    FirstTenantId,
                    "web",
                    healthy.Secrets.Value,
                    plan,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new TenantKeyRolloverResult
                {
                    Secrets = [],
                    AuditEvents = [auditEvent],
                    RemovedSecrets = [],
                }
            )
            .Verifiable(Times.Once);
        SetupSave();
        MockEventPublisher
            .Setup(x => x.PublishAsync(auditEvent, It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Once);

        await Service.RollOverAsync(CancellationToken.None);

        var record = Assert.Single(
            Logger.Collector.GetSnapshot(),
            record => record.Id.Id == EventIds.ResourceServerKeyRolloverFailed
        );
        Assert.Contains("'api'", record.Message);
    }

    [Fact]
    public async Task RollOverAsync_WhenAResourceServerLosesTheRace_PublishesNothingForIt()
    {
        // The publisher is strict: an event for the discarded change fails the test.
        SetupSpecifications();
        SetupClaim(claimed: true);
        SetupTeam();
        SetupStoreManager();
        SetupTenantPage(cursor: null, nextCursor: null, FirstTenantId);
        SetupTenantSettings(FirstTenantId);
        SetupSecrets(FirstTenantId, secrets: null);
        var resourceServer = CreateResourceServer(
            "api",
            isSystem: false,
            CreateOptedInSecret("api-key")
        );
        SetupResourceServerPage(resourceServer);
        SetupResourceServer(resourceServer);
        var plan = SetupPlan(resourceServer.Secrets.Value, empty: false, specifications: []);
        MockRollover
            .Setup(x =>
                x.ApplyToResourceServerAsync(
                    MockResourceServerStore.Object,
                    FirstTenantId,
                    "api",
                    resourceServer.Secrets.Value,
                    plan,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new TenantKeyRolloverResult
                {
                    Secrets = [],
                    AuditEvents = [CreateAuditEvent("api-key")],
                    RemovedSecrets = [],
                }
            )
            .Verifiable(Times.Once);
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new StoreConcurrencyException("lost"))
            .Verifiable(Times.Once);

        await Service.RollOverAsync(CancellationToken.None);

        var record = Assert.Single(
            Logger.Collector.GetSnapshot(),
            record => record.Id.Id == EventIds.ResourceServerKeyRolloverLostRace
        );
        Assert.Equal(LogLevel.Debug, record.Level);
    }

    [Fact]
    public async Task RollOverAsync_WhenATenantsSaveLosesTheRace_DestroysTheKeysItGenerated()
    {
        SetupSpecifications();
        SetupClaim(claimed: true);
        SetupTeam();
        SetupStoreManager();
        SetupTenantPage(cursor: null, nextCursor: null, FirstTenantId);

        var first = CreateSecret("first");
        var generated = CreateSecret("generated");
        SetupTenantSettings(FirstTenantId);
        SetupSecrets(FirstTenantId, [first]);
        var plan = SetupPlan([first], empty: false);
        MockRollover
            .Setup(x =>
                x.ApplyAsync(
                    MockTenantStore.Object,
                    FirstTenantId,
                    It.IsAny<IReadOnlyCollection<PersistedSecret>>(),
                    plan,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new TenantKeyRolloverResult
                {
                    Secrets = [],
                    AuditEvents = [],
                    RemovedSecrets = [],
                    GeneratedSecrets = [generated],
                }
            )
            .Verifiable(Times.Once);
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new StoreConcurrencyException("lost"))
            .Verifiable(Times.Once);
        SetupDestroy([generated]);

        await Service.RollOverAsync(CancellationToken.None);
    }

    [Fact]
    public async Task RollOverAsync_WhenATenantsSaveIsCanceled_LeavesTheKeysItGeneratedAndLogsTheFailure()
    {
        // A cancellation can arrive after the database committed, so the keys may be named by stored secrets: the
        // destroyer is strict, and a destroyed key fails the test.
        SetupSpecifications();
        SetupClaim(claimed: true);
        SetupTeam();
        SetupStoreManager();
        SetupTenantPage(cursor: null, nextCursor: null, FirstTenantId);

        var first = CreateSecret("first");
        var generated = CreateSecret("generated");
        SetupTenantSettings(FirstTenantId);
        SetupSecrets(FirstTenantId, [first]);
        var plan = SetupPlan([first], empty: false);
        MockRollover
            .Setup(x =>
                x.ApplyAsync(
                    MockTenantStore.Object,
                    FirstTenantId,
                    It.IsAny<IReadOnlyCollection<PersistedSecret>>(),
                    plan,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new TenantKeyRolloverResult
                {
                    Secrets = [],
                    AuditEvents = [],
                    RemovedSecrets = [],
                    GeneratedSecrets = [generated],
                }
            )
            .Verifiable(Times.Once);
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException())
            .Verifiable(Times.Once);

        await Service.RollOverAsync(CancellationToken.None);

        // A destroyer call would fail the pass with the strict mock's exception in place of the cancellation.
        var failure = Assert.Single(
            Logger.Collector.GetSnapshot(),
            record => record.Id.Id == EventIds.TenantKeyRolloverFailed
        );
        Assert.IsType<OperationCanceledException>(failure.Exception);
    }

    [Fact]
    public async Task RollOverAsync_WhenAResourceServersSaveLosesTheRace_DestroysTheKeysItGenerated()
    {
        SetupSpecifications();
        SetupClaim(claimed: true);
        SetupTeam();
        SetupStoreManager();
        SetupTenantPage(cursor: null, nextCursor: null, FirstTenantId);
        SetupTenantSettings(FirstTenantId);
        SetupSecrets(FirstTenantId, secrets: null);
        var resourceServer = CreateResourceServer(
            "api",
            isSystem: false,
            CreateOptedInSecret("api-key")
        );
        var generated = CreateSecret("generated");
        SetupResourceServerPage(resourceServer);
        SetupResourceServer(resourceServer);
        var plan = SetupPlan(resourceServer.Secrets.Value, empty: false, specifications: []);
        MockRollover
            .Setup(x =>
                x.ApplyToResourceServerAsync(
                    MockResourceServerStore.Object,
                    FirstTenantId,
                    "api",
                    resourceServer.Secrets.Value,
                    plan,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new TenantKeyRolloverResult
                {
                    Secrets = [],
                    AuditEvents = [],
                    RemovedSecrets = [],
                    GeneratedSecrets = [generated],
                }
            )
            .Verifiable(Times.Once);
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new StoreConcurrencyException("lost"))
            .Verifiable(Times.Once);
        SetupDestroy([generated]);

        await Service.RollOverAsync(CancellationToken.None);
    }

    [Fact]
    public async Task RollOverAsync_WhenAResourceServersSaveFailsWithoutAConflict_LeavesTheKeysItGeneratedAndLogsTheFailure()
    {
        // A save whose acknowledgement is lost fails after the database committed, so the keys may be named by stored
        // secrets: the destroyer is strict, and a destroyed key fails the test.
        SetupSpecifications();
        SetupClaim(claimed: true);
        SetupTeam();
        SetupStoreManager();
        SetupTenantPage(cursor: null, nextCursor: null, FirstTenantId);
        SetupTenantSettings(FirstTenantId);
        SetupSecrets(FirstTenantId, secrets: null);
        var resourceServer = CreateResourceServer(
            "api",
            isSystem: false,
            CreateOptedInSecret("api-key")
        );
        var generated = CreateSecret("generated");
        SetupResourceServerPage(resourceServer);
        SetupResourceServer(resourceServer);
        var plan = SetupPlan(resourceServer.Secrets.Value, empty: false, specifications: []);
        MockRollover
            .Setup(x =>
                x.ApplyToResourceServerAsync(
                    MockResourceServerStore.Object,
                    FirstTenantId,
                    "api",
                    resourceServer.Secrets.Value,
                    plan,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new TenantKeyRolloverResult
                {
                    Secrets = [],
                    AuditEvents = [],
                    RemovedSecrets = [],
                    GeneratedSecrets = [generated],
                }
            )
            .Verifiable(Times.Once);
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("store unavailable"))
            .Verifiable(Times.Once);

        await Service.RollOverAsync(CancellationToken.None);

        // A destroyer call would fail the resource server with the strict mock's exception in place of the save's.
        var failure = Assert.Single(
            Logger.Collector.GetSnapshot(),
            record => record.Id.Id == EventIds.ResourceServerKeyRolloverFailed
        );
        Assert.IsType<InvalidOperationException>(failure.Exception);
    }

    [Fact]
    public async Task RollOverAsync_WhenListingResourceServersFails_RollsOverTheNextTenant()
    {
        SetupNoKeysDestroyed();
        SetupSpecifications();
        SetupClaim(claimed: true);
        SetupTeam();
        SetupStoreManager();
        SetupTenantPage(cursor: null, nextCursor: null, FirstTenantId, SecondTenantId);
        SetupTenantSettings(FirstTenantId);
        SetupSecrets(FirstTenantId, secrets: null);

        // The first tenant's listing fails; the second tenant's listing reads no resource server.
        var listings = 0;
        MockResourceServerStore
            .Setup(x =>
                x.GetIdPageByManagedSecretAsync(
                    It.IsAny<string>(),
                    It.IsAny<PageRequest>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(() =>
                ++listings == 1
                    ? ValueTask.FromException<PagedResult<string>>(
                        new InvalidOperationException("boom")
                    )
                    : ValueTask.FromResult(
                        new PagedResult<string> { Items = [], NextCursor = null }
                    )
            )
            .Verifiable(Times.AtMost(int.MaxValue));
        var second = CreateSecret("second");
        SetupTenantSettings(SecondTenantId);
        SetupSecrets(SecondTenantId, [second]);
        var secondPlan = SetupPlan([second], empty: false);
        SetupApply(SecondTenantId, [second], secondPlan);
        SetupSave();
        SetupAnnouncement(SecondTenantId);

        await Service.RollOverAsync(CancellationToken.None);

        var record = Assert.Single(
            Logger.Collector.GetSnapshot(),
            record => record.Id.Id == EventIds.ResourceServerListingFailed
        );
        Assert.Contains("'acme'", record.Message);
    }

    [Fact]
    public async Task RollOverAsync_WhenAListedResourceServerIsSystem_LeavesIt()
    {
        SetupSpecifications();
        SetupClaim(claimed: true);
        SetupTeam();
        SetupStoreManager();
        SetupTenantPage(cursor: null, nextCursor: null, FirstTenantId);
        SetupTenantSettings(FirstTenantId);
        SetupSecrets(FirstTenantId, secrets: null);

        // The planner has no setup, so planning a system resource server throws, and the pass would log it.
        var system = CreateResourceServer(
            "system",
            isSystem: true,
            CreateOptedInSecret("system-key")
        );
        SetupResourceServerPage(system);
        SetupResourceServer(system);

        await Service.RollOverAsync(CancellationToken.None);

        Assert.DoesNotContain(
            Logger.Collector.GetSnapshot(),
            record => record.Exception is not null
        );
    }

    [Fact]
    public async Task RollOverAsync_WhenTheTenantsCustodyIsFenced_LeavesItsResourceServers()
    {
        SetupSpecifications();
        SetupClaim(claimed: true);
        SetupTeam();
        SetupStoreManager();
        SetupTenantPage(cursor: null, nextCursor: null, FirstTenantId);
        SetupTenantSettings(FirstTenantId);
        SetupSecrets(FirstTenantId, secrets: null);
        var resourceServer = CreateResourceServer(
            "api",
            isSystem: false,
            CreateOptedInSecret("api-key")
        );
        SetupResourceServerPage(resourceServer);
        SetupResourceServer(resourceServer);
        SetupPlan(resourceServer.Secrets.Value, empty: false, specifications: []);
        MockCustodyGuard
            .Setup(x => x.MayChangeKeysAsync(FirstTenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false)
            .Verifiable(Times.Once);

        // The rollover has no setup for the resource server, so applying the plan would throw and be logged.
        await Service.RollOverAsync(CancellationToken.None);

        Assert.DoesNotContain(
            Logger.Collector.GetSnapshot(),
            record => record.Exception is not null
        );
    }

    [Fact]
    public async Task RollOverAsync_WhenATenantHoldsNoKey_LeavesItToItsFirstMaterialization()
    {
        SetupSpecifications();
        SetupClaim(claimed: true);
        SetupTeam();
        SetupStoreManager();
        SetupTenantPage(cursor: null, nextCursor: null, FirstTenantId, SecondTenantId);

        // Strict mocks: no plan or announcement setup, so planning for a tenant without keys fails the test.
        SetupSecrets(FirstTenantId, secrets: null);
        SetupSecrets(SecondTenantId, secrets: []);

        await Service.RollOverAsync(CancellationToken.None);
    }

    [Fact]
    public async Task RollOverAsync_WhenTheSaveLosesARace_LeavesTheTenantToTheWinnerAndPublishesNothingForIt()
    {
        // The publisher is strict: an event for the discarded change fails the test.
        SetupSpecifications();
        SetupNoKeysDestroyed();
        SetupClaim(claimed: true);
        SetupTeam();
        SetupStoreManager();
        SetupTenantPage(cursor: null, nextCursor: null, FirstTenantId, SecondTenantId);

        var first = CreateSecret("first");
        var second = CreateSecret("second");
        SetupTenantSettings(FirstTenantId);
        SetupSecrets(FirstTenantId, [first]);
        var firstPlan = SetupPlan([first], empty: false);
        SetupApply(FirstTenantId, [first], firstPlan, CreateAuditEvent("first"));
        SetupTenantSettings(SecondTenantId);
        SetupSecrets(SecondTenantId, [second]);
        var secondPlan = SetupPlan([second], empty: false);
        var secondEvent = CreateAuditEvent("second");
        SetupApply(SecondTenantId, [second], secondPlan, secondEvent);
        MockEventPublisher
            .Setup(x => x.PublishAsync(secondEvent, It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Once);
        var saves = 0;
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(() =>
                ++saves == 1
                    ? ValueTask.FromException(new StoreConcurrencyException("lost"))
                    : ValueTask.CompletedTask
            )
            .Verifiable(Times.Exactly(2));
        SetupAnnouncement(SecondTenantId);

        await Service.RollOverAsync(CancellationToken.None);
    }

    [Fact]
    public async Task RollOverAsync_WhenATenantFails_ContinuesWithTheNextTenant()
    {
        SetupSpecifications();
        SetupNoKeysDestroyed();
        SetupClaim(claimed: true);
        SetupTeam();
        SetupStoreManager();
        SetupTenantPage(cursor: null, nextCursor: null, FirstTenantId, SecondTenantId);

        var second = CreateSecret("second");
        MockTenantStore
            .Setup(x => x.GetSecretsOrDefaultAsync(FirstTenantId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("boom"))
            .Verifiable();
        SetupTenantSettings(SecondTenantId);
        SetupSecrets(SecondTenantId, [second]);
        var plan = SetupPlan([second], empty: false);
        SetupApply(SecondTenantId, [second], plan);
        SetupSave();
        SetupAnnouncement(SecondTenantId);

        await Service.RollOverAsync(CancellationToken.None);
    }

    [Fact]
    public async Task RollOverAsync_WithADisabledTeam_SkipsItsTenantsAndJudgesEachEnabledTeamsTenantsByItsOwnSettings()
    {
        // The disabled team has no settings, tenant page or secrets setup on the strict mocks, and the log holds no
        // failure, so no work ran for it.
        var firstTeamSettings = CreateStrictMock<IReadOnlySettingCollection>().Object;
        var otherTeamSettings = CreateStrictMock<IReadOnlySettingCollection>().Object;
        SetupSpecifications();
        SetupNoKeysDestroyed();
        SetupClaim(claimed: true);
        SetupStoreManager();
        SetupTeams(
            (TeamId, false, firstTeamSettings),
            (DisabledTeamId, true, CreateStrictMock<IReadOnlySettingCollection>().Object),
            (OtherTeamId, false, otherTeamSettings)
        );
        SetupTeamTenantPage(TeamId, cursor: null, nextCursor: null, FirstTenantId);
        SetupTeamTenantPage(OtherTeamId, cursor: null, nextCursor: null, SecondTenantId);

        var first = CreateSecret("first");
        var second = CreateSecret("second");
        SetupTenantSettings(FirstTenantId, firstTeamSettings);
        SetupSecrets(FirstTenantId, [first]);
        var plan = SetupPlan([first], empty: false);
        SetupApply(FirstTenantId, [first], plan);
        SetupSave();
        SetupAnnouncement(FirstTenantId);
        SetupTenantSettings(SecondTenantId, otherTeamSettings);
        SetupSecrets(SecondTenantId, [second]);
        SetupPlan([second], empty: true);

        await Service.RollOverAsync(CancellationToken.None);

        Assert.DoesNotContain(
            Logger.Collector.GetSnapshot(),
            record => record.Level >= LogLevel.Warning
        );
    }

    [Fact]
    public async Task RollOverAsync_WhenAnAncestorTeamIsDisabled_SkipsTheTeam()
    {
        // The child team has no settings, tenant page or secrets setup on the strict mocks, and the log holds no
        // failure, so no work ran for it.
        SetupSpecifications();
        SetupClaim(claimed: true);
        MockStoreManagerFactory
            .Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(MockStoreManager.Object)
            .Verifiable();
        MockStoreManager
            .Setup(x => x.GetStore<ITeamStore>())
            .Returns(MockTeamStore.Object)
            .Verifiable();
        MockStoreManager.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask).Verifiable();
        MockTeamStore
            .Setup(x =>
                x.GetPageAsync(
                    It.Is<PageRequest>(page => page.Cursor == null && page.Limit == 100),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new PagedResult<PersistedTeam>
                {
                    Items = [CreateTeam(ChildTeamId, isDisabled: false, ["acme"])],
                    NextCursor = null,
                }
            )
            .Verifiable();
        MockTeamStore
            .Setup(x =>
                x.GetManyAsync(
                    It.Is<IReadOnlyCollection<string>>(ids => ids.SequenceEqual(new[] { "acme" })),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([CreateTeam("acme", isDisabled: true, [])])
            .Verifiable();

        await Service.RollOverAsync(CancellationToken.None);

        Assert.DoesNotContain(
            Logger.Collector.GetSnapshot(),
            record => record.Level >= LogLevel.Warning
        );
    }

    [Fact]
    public async Task RollOverAsync_WhenTwoTeamsShareAnEnabledAncestor_ReadsTheAncestorsOnceAndRollsBothOver()
    {
        const string SecondChildTeamId = "acme-api";
        var firstChildSettings = CreateStrictMock<IReadOnlySettingCollection>().Object;
        var secondChildSettings = CreateStrictMock<IReadOnlySettingCollection>().Object;
        SetupSpecifications();
        SetupNoKeysDestroyed();
        SetupClaim(claimed: true);
        SetupStoreManager();
        MockTeamStore
            .Setup(x =>
                x.GetPageAsync(
                    It.Is<PageRequest>(page => page.Cursor == null && page.Limit == 100),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new PagedResult<PersistedTeam>
                {
                    Items =
                    [
                        CreateTeam(ChildTeamId, isDisabled: false, ["acme"]),
                        CreateTeam(SecondChildTeamId, isDisabled: false, ["acme"]),
                    ],
                    NextCursor = null,
                }
            )
            .Verifiable();
        MockTeamStore
            .Setup(x =>
                x.GetManyAsync(
                    It.Is<IReadOnlyCollection<string>>(ids => ids.SequenceEqual(new[] { "acme" })),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([CreateTeam("acme", isDisabled: false, [])])
            .Verifiable();
        SetupTeamSettings(ChildTeamId, firstChildSettings);
        SetupTeamSettings(SecondChildTeamId, secondChildSettings);
        SetupTeamTenantPage(ChildTeamId, cursor: null, nextCursor: null, FirstTenantId);
        SetupTeamTenantPage(SecondChildTeamId, cursor: null, nextCursor: null, SecondTenantId);

        var first = CreateSecret("first");
        var second = CreateSecret("second");
        SetupTenantSettings(FirstTenantId, firstChildSettings);
        SetupSecrets(FirstTenantId, [first]);
        var firstPlan = SetupPlan([first], empty: false);
        SetupApply(FirstTenantId, [first], firstPlan);
        SetupTenantSettings(SecondTenantId, secondChildSettings);
        SetupSecrets(SecondTenantId, [second]);
        var secondPlan = SetupPlan([second], empty: false);
        SetupApply(SecondTenantId, [second], secondPlan);
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Exactly(2));
        SetupAnnouncement(FirstTenantId);
        SetupAnnouncement(SecondTenantId);

        await Service.RollOverAsync(CancellationToken.None);

        MockTeamStore.Verify(
            x =>
                x.GetManyAsync(
                    It.IsAny<IReadOnlyCollection<string>>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once()
        );
    }

    [Fact]
    public async Task RollOverAsync_WhenATeamFails_ContinuesWithTheNextTeam()
    {
        var otherTeamSettings = CreateStrictMock<IReadOnlySettingCollection>().Object;
        SetupSpecifications();
        SetupNoKeysDestroyed();
        SetupClaim(claimed: true);
        SetupStoreManager();
        SetupTeamPage((TeamId, false), (OtherTeamId, false));
        SetupTeamSettings(OtherTeamId, otherTeamSettings);

        // The first team's settings cannot be resolved, so its tenants are not read.
        MockEffectiveSettingsResolver
            .Setup(x => x.ResolveTeamAsync(TeamId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("boom"))
            .Verifiable();
        SetupTeamTenantPage(OtherTeamId, cursor: null, nextCursor: null, SecondTenantId);

        var second = CreateSecret("second");
        SetupTenantSettings(SecondTenantId, otherTeamSettings);
        SetupSecrets(SecondTenantId, [second]);
        var plan = SetupPlan([second], empty: false);
        SetupApply(SecondTenantId, [second], plan);
        SetupSave();
        SetupAnnouncement(SecondTenantId);

        await Service.RollOverAsync(CancellationToken.None);
    }

    #endregion

    #region ExecuteAsync Tests

    [Fact]
    public async Task ExecuteAsync_RollsOverOnceThePlatformIsMaterializedAndAgainAtEveryTick()
    {
        var timerCreated = new TaskCompletionSource<(TimerCallback Callback, object? State)>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var mockTimer = CreateStrictMock<ITimer>();
        // The mock stands for the synchronous Dispose() the code under test calls (ADR-1555).
#pragma warning disable NCID0007
        mockTimer.Setup(x => x.Dispose()).Verifiable();
#pragma warning restore NCID0007
        var mockTimeProvider = CreateStrictMock<TimeProvider>();
        mockTimeProvider
            .Setup(x =>
                x.CreateTimer(It.IsAny<TimerCallback>(), It.IsAny<object?>(), Interval, Interval)
            )
            .Callback(
                (TimerCallback callback, object? state, TimeSpan _, TimeSpan _) =>
                    timerCreated.SetResult((callback, state))
            )
            .Returns(mockTimer.Object)
            .Verifiable();
        mockTimeProvider.Setup(x => x.GetUtcNow()).Returns(Now).Verifiable();
        MockPlatformAccessor
            .Setup(x => x.GetPlatformAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(MockPlatform.Object)
            .Verifiable();
        SetupSpecifications();

        // The first pass, at start, finds the window taken; the second, at the tick, fails outright; the third runs: a
        // loop that ends after one pass or on a failed pass fails the test.
        var failure = new InvalidOperationException("boom");
        var name = PeriodicPassClaims.CreateName(
            HostOptions.Value,
            TenantKeyRolloverService.PassName
        );
        var window = TimeWindow.Containing(Now, Interval);
        var passes = 0;
        var passed = new[]
        {
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
        };
        MockClaimService
            .Setup(x =>
                x.TryClaimAsync(
                    name,
                    window,
                    It.IsAny<TimeToLive>(),
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(() =>
            {
                var pass = passes++;
                passed[pass].SetResult();
                return pass == 1 ? throw failure : ValueTask.FromResult(ClaimStatus.Taken);
            })
            .Verifiable(Times.Exactly(3));
        using var service = CreateService(mockTimeProvider.Object, MockClaimService.Object);

        await service.StartAsync(CancellationToken.None);
        await passed[0].Task.WaitAsync(WaitTimeout);
        var (tick, state) = await timerCreated.Task.WaitAsync(WaitTimeout);
        tick(state);
        await passed[1].Task.WaitAsync(WaitTimeout);
        tick(state);
        await passed[2].Task.WaitAsync(WaitTimeout);
        await service.StopAsync(CancellationToken.None);

        Assert.NotNull(service.ExecuteTask);
        Assert.True(service.ExecuteTask.IsCompletedSuccessfully);
    }

    #endregion

    #region Scaffolding

    private static bool IsTenantDocument(JsonElement element, string tenantId) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty("tenant", out var value)
        && value.GetString() == tenantId;

    private static PersistedSecret CreateSecret(string secretId) =>
        TenantKeyTestData.CreateSecret(
            secretId,
            Now.AddDays(-30),
            Now.AddDays(-30),
            Now.AddDays(60),
            Now.AddDays(67)
        );

    private static PersistedTeam CreateTeam(
        string teamId,
        bool isDisabled,
        IReadOnlyList<string> ancestorTeamIds
    ) =>
        new PersistedTeamBuilder
        {
            TeamId = teamId,
            IsDisabled = isDisabled,
            AncestorTeamIds = ancestorTeamIds,
            ConcurrencyToken = "token",
            SettingsConcurrencyToken = "token",
        }.Build();

    private void SetupSpecifications() =>
        MockPolicy
            .Setup(x => x.ResolveSpecifications(KeyProvisioning))
            .Returns(
                new TenantKeySpecificationResolution
                {
                    Specifications = [TenantKeyTestData.Rs256],
                    Errors = [],
                }
            )
            .Verifiable();

    private void SetupClaim(bool claimed)
    {
        var name = PeriodicPassClaims.CreateName(
            HostOptions.Value,
            TenantKeyRolloverService.PassName
        );
        var window = TimeWindow.Containing(Now, Interval);
        var status = claimed ? ClaimStatus.Claimed : ClaimStatus.Taken;
        MockClaimService
            .Setup(x =>
                x.TryClaimAsync(
                    name,
                    window,
                    It.IsAny<TimeToLive>(),
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(status)
            .Verifiable(Times.Once());
    }

    // The pass's one enabled team, whose effective settings are TeamSettings.
    private void SetupTeam() => SetupTeams((TeamId, false, TeamSettings));

    // Pages the teams, each with its disabled flag, and resolves the effective settings of each enabled one.
    private void SetupTeams(
        params (string TeamId, bool IsDisabled, IReadOnlySettingCollection Settings)[] teams
    )
    {
        SetupTeamPage(teams.Select(team => (team.TeamId, team.IsDisabled)).ToArray());
        foreach (var team in teams.Where(team => !team.IsDisabled))
            SetupTeamSettings(team.TeamId, team.Settings);
    }

    private void SetupTeamSettings(string teamId, IReadOnlySettingCollection settings) =>
        MockEffectiveSettingsResolver
            .Setup(x => x.ResolveTeamAsync(teamId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(settings)
            .Verifiable();

    // Pages the teams only, each with its disabled flag.
    private void SetupTeamPage(params (string TeamId, bool IsDisabled)[] teams)
    {
        PersistedTeam[] items =
        [
            .. teams.Select(team => CreateTeam(team.TeamId, team.IsDisabled, [])),
        ];
        MockTeamStore
            .Setup(x =>
                x.GetPageAsync(
                    It.Is<PageRequest>(page => page.Cursor == null && page.Limit == 100),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new PagedResult<PersistedTeam> { Items = items, NextCursor = null })
            .Verifiable();
    }

    private void SetupStoreManager()
    {
        MockStoreManagerFactory
            .Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(MockStoreManager.Object)
            .Verifiable();
        MockStoreManager
            .Setup(x => x.GetStore<ITenantStore>())
            .Returns(MockTenantStore.Object)
            .Verifiable();

        // A tenant holds no resource server unless a test pages some, and a pass that never reaches a tenant's resource
        // servers, such as a fenced one, reads none.
        MockStoreManager
            .Setup(x => x.GetStore<IResourceServerStore>())
            .Returns(MockResourceServerStore.Object)
            .Verifiable(Times.AtMost(int.MaxValue));
        MockResourceServerStore
            .Setup(x =>
                x.GetIdPageByManagedSecretAsync(
                    It.IsAny<string>(),
                    It.IsAny<PageRequest>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new PagedResult<string> { Items = [], NextCursor = null })
            .Verifiable(Times.AtMost(int.MaxValue));
        MockStoreManager
            .Setup(x => x.GetStore<ITeamStore>())
            .Returns(MockTeamStore.Object)
            .Verifiable();
        MockStoreManager.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask).Verifiable();
    }

    // Every test that saves commits one tenant's change exactly once.
    private void SetupSave() =>
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Once);

    private void SetupTenantPage(string? cursor, string? nextCursor, params string[] tenantIds) =>
        SetupTeamTenantPage(TeamId, cursor, nextCursor, tenantIds);

    private void SetupTeamTenantPage(
        string teamId,
        string? cursor,
        string? nextCursor,
        params string[] tenantIds
    ) =>
        MockTenantStore
            .Setup(x =>
                x.GetSettingsPageAsync(
                    teamId,
                    It.Is<PageRequest>(page => page.Cursor == cursor && page.Limit == 100),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new PagedResult<PersistedTenantSettings>
                {
                    Items = [.. tenantIds.Select(CreateTenantSettings)],
                    NextCursor = nextCursor,
                }
            )
            .Verifiable();

    private static PersistedTenantSettings CreateTenantSettings(string tenantId) =>
        new PersistedTenantBuilder
        {
            TenantId = tenantId,
            Settings = JsonElement.Parse($$"""{"tenant":"{{tenantId}}"}"""),
        }.BuildSettings();

    private Dictionary<string, IReadOnlySettingCollection> TenantSettings { get; } = [];

    private void SetupTenantSettings(string tenantId, IReadOnlySettingCollection? parent = null)
    {
        var settings = CreateStrictMock<IReadOnlySettingCollection>().Object;
        TenantSettings[tenantId] = settings;
        MockEffectiveSettingsResolver
            .Setup(x =>
                x.Resolve(
                    parent ?? TeamSettings,
                    OpenIdSettingScopes.Tenant,
                    It.Is<JsonElement>(e => IsTenantDocument(e, tenantId))
                )
            )
            .Returns(settings)
            .Verifiable();
    }

    private void SetupSecrets(string tenantId, IReadOnlyCollection<PersistedSecret>? secrets)
    {
        var tenantSecrets = secrets is null
            ? null
            : new PersistedTenantBuilder { TenantId = tenantId, Secrets = secrets }.BuildSecrets();
        MockTenantStore
            .Setup(x => x.GetSecretsOrDefaultAsync(tenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenantSecrets)
            .Verifiable();
    }

    private TenantKeyRolloverPlan SetupPlan(
        IReadOnlyCollection<PersistedSecret> held,
        bool empty,
        IReadOnlyList<TenantKeySpecification>? specifications = null
    )
    {
        specifications ??= [TenantKeyTestData.Rs256];
        var plan = new TenantKeyRolloverPlan { Now = Now };
        if (!empty)
        {
            plan.Removals.Add(held.First());
        }

        MockPlanner
            .Setup(x =>
                x.Plan(
                    It.Is<IReadOnlyList<TenantKeySpecification>>(actual =>
                        actual.SequenceEqual(specifications)
                    ),
                    held,
                    It.IsAny<IReadOnlySettingCollection>(),
                    Now
                )
            )
            .Returns(plan)
            .Verifiable();
        return plan;
    }

    private static PersistedSecret CreateOptedInSecret(string secretId) =>
        TenantKeyTestData.CreateSecret(
            secretId,
            Now.AddDays(-30),
            Now.AddDays(-30),
            Now.AddDays(60),
            Now.AddDays(67),
            managedBy: SecretManagers.KeyRollover
        );

    private static PersistedResourceServer CreateResourceServer(
        string resourceServerId,
        bool isSystem,
        params PersistedSecret[] secrets
    ) =>
        new PersistedResourceServerBuilder
        {
            TenantId = FirstTenantId,
            ResourceServerId = resourceServerId,
            Identifier = $"https://{resourceServerId}.example.com",
            IsSystem = isSystem,
            Secrets = secrets,
        }.Build();

    private void SetupResourceServerPage(params PersistedResourceServer[] resourceServers) =>
        MockResourceServerStore
            .Setup(x =>
                x.GetIdPageByManagedSecretAsync(
                    SecretManagers.KeyRollover,
                    It.Is<PageRequest>(page => page.Cursor == null && page.Limit == 100),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new PagedResult<string>
                {
                    Items = [.. resourceServers.Select(x => x.ResourceServerId)],
                    NextCursor = null,
                }
            )
            .Verifiable();

    private void SetupResourceServer(PersistedResourceServer resourceServer) =>
        MockResourceServerStore
            .Setup(x =>
                x.GetOrDefaultAsync(resourceServer.ResourceServerId, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(resourceServer)
            .Verifiable();

    private void SetupApply(
        string tenantId,
        IReadOnlyCollection<PersistedSecret> held,
        TenantKeyRolloverPlan plan,
        params TenantKeyAuditEvent[] auditEvents
    ) => SetupApplyRemoving(tenantId, held, plan, [], auditEvents);

    private void SetupApplyRemoving(
        string tenantId,
        IReadOnlyCollection<PersistedSecret> held,
        TenantKeyRolloverPlan plan,
        IReadOnlyList<PersistedSecret> removedSecrets,
        params TenantKeyAuditEvent[] auditEvents
    ) =>
        MockRollover
            .Setup(x =>
                x.ApplyAsync(
                    MockTenantStore.Object,
                    tenantId,
                    held,
                    plan,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new TenantKeyRolloverResult
                {
                    Secrets = [],
                    AuditEvents = [.. auditEvents],
                    RemovedSecrets = removedSecrets,
                }
            )
            .Verifiable();

    private void SetupDestroy(
        IReadOnlyList<PersistedSecret> removedSecrets,
        Action? onDestroy = null
    ) =>
        MockRemoteSecretDestroyer
            .Setup(x =>
                x.DestroyAsync(
                    It.Is<IReadOnlyCollection<PersistedSecret>>(secrets =>
                        secrets.SequenceEqual(removedSecrets)
                    )
                )
            )
            .Returns(() =>
            {
                onDestroy?.Invoke();
                return ValueTask.CompletedTask;
            })
            .Verifiable(Times.Once);

    // A change that removes no key still reaches the destroyer, with an empty collection; a test that removes keys sets
    // up its own call, so a destroyer call for any other keys fails the strict mock.
    private void SetupNoKeysDestroyed() =>
        MockRemoteSecretDestroyer
            .Setup(x =>
                x.DestroyAsync(It.Is<IReadOnlyCollection<PersistedSecret>>(x => x.Count == 0))
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

    private static TenantKeyAuditEvent CreateAuditEvent(string secretId) =>
        new()
        {
            EventId = Guid.CreateVersion7(Now),
            EventTime = Now,
            EventSource = AuditEventSources.OpenId,
            TenantId = FirstTenantId,
            Actor = AuditActor.System,
            Outcome = AuditOutcome.Success,
            Change = TenantKeyChanges.Removed,
            Reason = TenantKeyChangeReasons.Expired,
            SecretId = secretId,
            KeyId = secretId,
            SecretType = SecretKeyTypes.Rsa,
            Algorithm = "RS256",
            Use = SecretKeyUses.Signature,
            ActivatesWhen = Now.AddDays(-30),
            RetiresWhen = Now.AddDays(60),
            ExpiresWhen = Now.AddDays(67),
        };

    private void SetupAnnouncement(string tenantId) =>
        MockMediator
            .Setup(x =>
                x.SendAsync(
                    It.Is<TenantChangedCommand>(command =>
                        command.TenantId == tenantId && !command.SettingsChanged
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

    #endregion
}
