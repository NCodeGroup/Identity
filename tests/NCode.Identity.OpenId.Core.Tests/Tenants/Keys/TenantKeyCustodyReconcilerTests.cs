// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Coordination;
using NCode.Identity.OpenId.Core.Tests.Coordination;
using NCode.Identity.OpenId.GlobalDirectory;
using NCode.Identity.OpenId.Logging;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.OpenId.Persistence.Tenants;
using NCode.Identity.OpenId.Tenants.Keys;
using NCode.Identity.Persistence.Stores;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Tenants.Keys;

public sealed class TenantKeyCustodyReconcilerTests : BaseTests
{
    private const string CellName = "cell-1";
    private const string OtherCell = "cell-2";

    private Mock<IPlatformTopology> MockTopology { get; }
    private Mock<ITenantDirectory> MockTenantDirectory { get; }
    private Mock<IStoreManagerFactory> MockStoreManagerFactory { get; }
    private Mock<IStoreManager> MockStoreManager { get; }
    private Mock<ITenantStore> MockTenantStore { get; }
    private Mock<IAmbientTenantAccessor> MockAmbientTenantAccessor { get; }
    private Mock<IClaimService> MockClaimService { get; }
    private IOptions<CoordinationHostOptions> HostOptions { get; } =
        SingleNodeCoordination.CreateHostOptions();
    private FakeTimeProvider TimeProvider { get; } =
        new(new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private FakeLogger<TenantKeyCustodyReconciler> Logger { get; } = new();

    private TenantKeyCustodyReconciler Reconciler { get; }

    public TenantKeyCustodyReconcilerTests()
    {
        MockTopology = CreateStrictMock<IPlatformTopology>();
        MockTenantDirectory = CreateStrictMock<ITenantDirectory>();
        MockStoreManagerFactory = CreateStrictMock<IStoreManagerFactory>();
        MockStoreManager = CreateStrictMock<IStoreManager>();
        MockTenantStore = CreateStrictMock<ITenantStore>();
        MockAmbientTenantAccessor = CreateStrictMock<IAmbientTenantAccessor>();
        MockClaimService = CreateStrictMock<IClaimService>();

        MockStoreManagerFactory
            .Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(MockStoreManager.Object);
        MockStoreManager.Setup(x => x.GetStore<ITenantStore>()).Returns(MockTenantStore.Object);
        MockStoreManager.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask);
        MockAmbientTenantAccessor
            .Setup(x => x.BeginUnscoped("tenant key custody reconciliation"))
            .Returns(Mock.Of<IDisposable>());

        Reconciler = CreateReconciler(MockClaimService.Object);
    }

    private TenantKeyCustodyReconciler CreateReconciler(IClaimService claimService) =>
        new(
            MockTopology.Object,
            MockTenantDirectory.Object,
            MockStoreManagerFactory.Object,
            MockAmbientTenantAccessor.Object,
            claimService,
            HostOptions,
            Options.Create(new CellOptions { Name = CellName }),
            TimeProvider,
            Logger
        );

    private void SetupClaim(bool claimed) =>
        MockClaimService
            .Setup(x =>
                x.TryClaimAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<TimeWindow>(),
                    It.IsAny<TimeToLive>(),
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(claimed ? ClaimStatus.Claimed : ClaimStatus.Taken)
            .Verifiable(Times.Once());

    private void SetupIncoming(params string[] tenantIds) =>
        MockTenantStore
            .Setup(x =>
                x.ListTenantIdsByKeyCustodyAsync(
                    TenantKeyCustody.Incoming,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(tenantIds);

    private void SetupPlacement(string tenantId, string? cell) =>
        MockTenantDirectory
            .Setup(x => x.GetPlacementOrDefaultAsync(tenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                cell is null
                    ? null
                    : new TenantPlacement
                    {
                        TenantId = tenantId,
                        Cell = cell,
                        Region = "region-1",
                    }
            );

    private void SetupStoredCustody(string tenantId, string custody)
    {
        var tenant = new PersistedTenantBuilder { TenantId = tenantId }.Build();
        tenant.KeyCustody = custody;
        MockTenantStore
            .Setup(x => x.GetOrDefaultAsync(tenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(tenant);
    }

    [Fact]
    public async Task ExecuteAsync_WhenAPassFails_ReconcilesAgainAtTheNextTick()
    {
        var waitTimeout = TimeSpan.FromSeconds(5);
        var interval = TimeSpan.FromMinutes(15);
        var now = new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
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
                x.CreateTimer(It.IsAny<TimerCallback>(), It.IsAny<object?>(), interval, interval)
            )
            .Callback(
                (TimerCallback callback, object? state, TimeSpan _, TimeSpan _) =>
                    timerCreated.SetResult((callback, state))
            )
            .Returns(mockTimer.Object)
            .Verifiable();
        mockTimeProvider.Setup(x => x.GetUtcNow()).Returns(now).Verifiable();
        MockTopology.SetupGet(x => x.HasDirectory).Returns(true);

        var secondPass = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var thirdPass = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var claims = 0;
        MockClaimService
            .Setup(x =>
                x.TryClaimAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<TimeWindow>(),
                    It.IsAny<TimeToLive>(),
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(() =>
            {
                switch (++claims)
                {
                    case 1:
                        throw new InvalidOperationException("unreachable");
                    case 2:
                        secondPass.SetResult();
                        break;
                    default:
                        thirdPass.SetResult();
                        break;
                }

                return ValueTask.FromResult(ClaimStatus.Taken);
            })
            .Verifiable(Times.Exactly(3));
        using var reconciler = new TenantKeyCustodyReconciler(
            MockTopology.Object,
            MockTenantDirectory.Object,
            MockStoreManagerFactory.Object,
            MockAmbientTenantAccessor.Object,
            MockClaimService.Object,
            HostOptions,
            Options.Create(
                new CellOptions { Name = CellName, KeyCustodyReconcileInterval = interval }
            ),
            mockTimeProvider.Object,
            Logger
        );

        await reconciler.StartAsync(CancellationToken.None);
        var (tick, state) = await timerCreated.Task.WaitAsync(waitTimeout);
        tick(state);
        await secondPass.Task.WaitAsync(waitTimeout);
        tick(state);
        await thirdPass.Task.WaitAsync(waitTimeout);
        await reconciler.StopAsync(CancellationToken.None);

        Assert.NotNull(reconciler.ExecuteTask);
        Assert.True(reconciler.ExecuteTask.IsCompletedSuccessfully);
        Assert.Equal(3, claims);
        Assert.Single(
            Logger.Collector.GetSnapshot(),
            x => x.Id.Id == EventIds.TenantKeyCustodyPassFailed
        );
    }

    [Fact]
    public async Task ReconcileAsync_WhenTenantIsNoLongerIncoming_LeavesItsCustody()
    {
        MockTopology.SetupGet(x => x.HasDirectory).Returns(true);
        SetupClaim(true);
        SetupIncoming("t1");
        SetupPlacement("t1", CellName);
        SetupStoredCustody("t1", TenantKeyCustody.Outgoing);

        await Reconciler.ReconcileAsync(CancellationToken.None);

        MockTenantStore.Verify(
            x =>
                x.SetKeyCustodyAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
        MockStoreManager.Verify(
            x => x.SaveChangesAsync(It.IsAny<CancellationToken>()),
            Times.Never
        );
        Assert.DoesNotContain(
            Logger.Collector.GetSnapshot(),
            record => record.Id.Id == EventIds.TenantKeyCustodyHeld
        );
    }

    [Fact]
    public async Task ReconcileAsync_WhenTheSaveConflicts_LeavesTheTenantForTheNextPass()
    {
        MockTopology.SetupGet(x => x.HasDirectory).Returns(true);
        SetupClaim(true);
        SetupIncoming("t1");
        SetupPlacement("t1", CellName);
        SetupStoredCustody("t1", TenantKeyCustody.Incoming);
        MockTenantStore
            .Setup(x =>
                x.SetKeyCustodyAsync(
                    "t1",
                    TenantKeyCustody.Held,
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(true);
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new StoreConcurrencyException("conflict"));

        await Reconciler.ReconcileAsync(CancellationToken.None);

        var records = Logger.Collector.GetSnapshot();
        Assert.Contains(
            records,
            record =>
                record.Id.Id == EventIds.TenantKeyCustodyTenantFailed
                && record.Message.Contains("'t1'")
        );
        Assert.DoesNotContain(records, record => record.Id.Id == EventIds.TenantKeyCustodyHeld);
    }

    [Fact]
    public async Task ReconcileAsync_WhenDirectoryPlacesTenantHere_SetsHeld()
    {
        MockTopology.SetupGet(x => x.HasDirectory).Returns(true);
        SetupClaim(true);
        SetupIncoming("t1");
        SetupPlacement("t1", CellName);
        SetupStoredCustody("t1", TenantKeyCustody.Incoming);
        MockTenantStore
            .Setup(x =>
                x.SetKeyCustodyAsync(
                    "t1",
                    TenantKeyCustody.Held,
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(true);
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask);

        await Reconciler.ReconcileAsync(CancellationToken.None);

        MockStoreManager.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ReconcileAsync_WhenDirectoryPlacesTenantElsewhereOrNowhere_LeavesIncoming()
    {
        MockTopology.SetupGet(x => x.HasDirectory).Returns(true);
        SetupClaim(true);
        SetupIncoming("t1", "t2");
        SetupPlacement("t1", OtherCell);
        SetupPlacement("t2", null);

        await Reconciler.ReconcileAsync(CancellationToken.None);

        MockTenantStore.Verify(
            x =>
                x.SetKeyCustodyAsync(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task ReconcileAsync_WhenDirectoryUnavailable_SkipsThePass()
    {
        MockTopology.SetupGet(x => x.HasDirectory).Returns(true);
        SetupClaim(true);
        SetupIncoming("t1", "t2");
        MockTenantDirectory
            .Setup(x => x.GetPlacementOrDefaultAsync("t1", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DirectoryUnavailableException("down"));

        await Reconciler.ReconcileAsync(CancellationToken.None);

        MockTenantDirectory.Verify(
            x => x.GetPlacementOrDefaultAsync("t2", It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    [Fact]
    public async Task ReconcileAsync_WhenOneTenantFails_HoldsTheNextTenant()
    {
        MockTopology.SetupGet(x => x.HasDirectory).Returns(true);
        SetupClaim(true);
        SetupIncoming("t1", "t2");
        MockTenantDirectory
            .Setup(x => x.GetPlacementOrDefaultAsync("t1", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("store error"));
        SetupPlacement("t2", CellName);
        SetupStoredCustody("t2", TenantKeyCustody.Incoming);
        MockTenantStore
            .Setup(x =>
                x.SetKeyCustodyAsync(
                    "t2",
                    TenantKeyCustody.Held,
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(true);
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask);

        await Reconciler.ReconcileAsync(CancellationToken.None);

        MockTenantStore.Verify(
            x =>
                x.SetKeyCustodyAsync(
                    "t2",
                    TenantKeyCustody.Held,
                    null,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task ReconcileAsync_WithAConfiguredInterval_ClaimsTheWindowOfThatLength()
    {
        var reconciler = new TenantKeyCustodyReconciler(
            MockTopology.Object,
            MockTenantDirectory.Object,
            MockStoreManagerFactory.Object,
            MockAmbientTenantAccessor.Object,
            MockClaimService.Object,
            HostOptions,
            Options.Create(
                new CellOptions
                {
                    Name = CellName,
                    KeyCustodyReconcileInterval = TimeSpan.FromHours(1),
                }
            ),
            TimeProvider,
            Logger
        );
        MockTopology.SetupGet(x => x.HasDirectory).Returns(true);
        var start = TimeProvider.GetUtcNow();
        var length = TimeSpan.FromHours(1);
        var window = new TimeWindow(start, length);
        MockClaimService
            .Setup(x =>
                x.TryClaimAsync(
                    It.IsAny<CoordinationKey>(),
                    window,
                    It.IsAny<TimeToLive>(),
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(ClaimStatus.Taken);

        await reconciler.ReconcileAsync(CancellationToken.None);

        MockClaimService.VerifyAll();
    }

    [Fact]
    public async Task ReconcileAsync_OnTwoNodes_RunsOncePerWindow()
    {
        MockTopology.SetupGet(x => x.HasDirectory).Returns(true);
        SetupIncoming();
        await using var coordination = SingleNodeCoordination.CreateServiceProvider(TimeProvider);
        var claimService = coordination.GetRequiredService<IClaimService>();
        using var first = CreateReconciler(claimService);
        using var second = CreateReconciler(claimService);

        await first.ReconcileAsync(CancellationToken.None);
        await second.ReconcileAsync(CancellationToken.None);
        var interval = TimeSpan.FromMinutes(15);
        TimeProvider.Advance(interval);
        await second.ReconcileAsync(CancellationToken.None);

        MockTenantStore.Verify(
            x =>
                x.ListTenantIdsByKeyCustodyAsync(
                    TenantKeyCustody.Incoming,
                    It.IsAny<CancellationToken>()
                ),
            Times.Exactly(2)
        );
    }

    [Fact]
    public async Task ReconcileAsync_WhenAnotherReplicaClaimedTheWindow_DoesNothing()
    {
        MockTopology.SetupGet(x => x.HasDirectory).Returns(true);
        SetupClaim(false);

        await Reconciler.ReconcileAsync(CancellationToken.None);

        MockStoreManagerFactory.Verify(
            x => x.CreateAsync(It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    [Fact]
    public async Task ReconcileAsync_WhenPlatformHasNoDirectory_DoesNothing()
    {
        MockTopology.SetupGet(x => x.HasDirectory).Returns(false);

        await Reconciler.ReconcileAsync(CancellationToken.None);

        Assert.Empty(MockClaimService.Invocations);
    }
}
