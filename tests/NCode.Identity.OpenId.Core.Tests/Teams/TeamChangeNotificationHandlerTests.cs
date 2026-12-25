// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.OpenId.Teams;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Persistence.Stores;
using NCode.PropertyBag;
using Xunit;

namespace NCode.Identity.OpenId.Core.Teams;

public sealed class TeamChangeNotificationHandlerTests : IDisposable
{
    private const string TeamId = "platform";

    private MockRepository Mocks { get; } = new(MockBehavior.Strict);
    private Mock<IOpenIdTeamCache> MockTeamCache { get; }
    private Mock<IOpenIdTenantCache> MockTenantCache { get; }
    private Mock<IStoreManagerFactory> MockStoreManagerFactory { get; }
    private Mock<IStoreManager> MockStoreManager { get; }
    private Mock<ITeamStore> MockTeamStore { get; }
    private TeamChangeNotificationHandler Handler { get; }

    public TeamChangeNotificationHandlerTests()
    {
        MockTeamCache = Mocks.Create<IOpenIdTeamCache>();
        MockTenantCache = Mocks.Create<IOpenIdTenantCache>();
        MockStoreManagerFactory = Mocks.Create<IStoreManagerFactory>();
        MockStoreManager = Mocks.Create<IStoreManager>();
        MockTeamStore = Mocks.Create<ITeamStore>();
        Handler = new TeamChangeNotificationHandler(
            MockTeamCache.Object,
            MockTenantCache.Object,
            MockStoreManagerFactory.Object,
            NullLogger<TeamChangeNotificationHandler>.Instance
        );
    }

    public void Dispose()
    {
        Mocks.Verify();
    }

    #region Topic Tests

    [Fact]
    public void Topic_IsTheTeamChangedTopic()
    {
        Assert.Equal("team-changed", Handler.Topic);
        Assert.Equal(TeamChangeNotificationHandler.TopicName, Handler.Topic);
    }

    #endregion

    #region HandleAsync Tests

    [Fact]
    public async Task HandleAsync_EvictsTheAnnouncedTeamAndItsTenants()
    {
        MockTeamCache
            .Setup(x =>
                x.RemoveAsync(TeamId, It.IsAny<IPropertyBag>(), It.IsAny<CancellationToken>())
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        MockTenantCache
            .Setup(x =>
                x.RemoveTeamAsync(TeamId, It.IsAny<IPropertyBag>(), It.IsAny<CancellationToken>())
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await Handler.HandleAsync(TeamId, CancellationToken.None);
    }

    [Fact]
    public async Task HandleAsync_WhenTheTeamRemovalFails_StillEvictsTheTenantsAndThrows()
    {
        var failure = new InvalidOperationException("The removal failed.");
        MockTeamCache
            .Setup(x =>
                x.RemoveAsync(TeamId, It.IsAny<IPropertyBag>(), It.IsAny<CancellationToken>())
            )
            .Returns(() => ValueTask.FromException(failure))
            .Verifiable();
        MockTenantCache
            .Setup(x =>
                x.RemoveTeamAsync(TeamId, It.IsAny<IPropertyBag>(), It.IsAny<CancellationToken>())
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Handler.HandleAsync(TeamId, CancellationToken.None)
        );

        Assert.Same(failure, thrown);
    }

    #endregion

    #region HandleResyncAsync Tests

    [Fact]
    public async Task HandleResyncAsync_WhenNothingIsCached_ReadsNoStore()
    {
        SetupRevisions([], []);

        await Handler.HandleResyncAsync(CancellationToken.None);
    }

    [Fact]
    public async Task HandleResyncAsync_EvictsOnlyTheTeamsWhoseRowChangedOrIsGone()
    {
        SetupRevisions(
            [new TeamRevision("acme", "a1"), new TeamRevision("globex", "g1")],
            [new TeamRevision("initech", "i1"), new TeamRevision("acme", "a1")]
        );
        SetupStore(
            ids => Assert.Equal(3, ids.Count),
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["acme"] = "a1",
                ["globex"] = "g2",
            }
        );
        SetupEviction("globex");
        SetupEviction("initech");

        await Handler.HandleResyncAsync(CancellationToken.None);
    }

    [Fact]
    public async Task HandleResyncAsync_WhenTheTenantsWereMaterializedUnderAnOlderRevision_EvictsTheTeam()
    {
        SetupRevisions([new TeamRevision("acme", "a1")], [new TeamRevision("acme", "a0")]);
        SetupStore(
            ids => Assert.Equal(["acme"], ids),
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["acme"] = "a1" }
        );
        SetupEviction("acme");

        await Handler.HandleResyncAsync(CancellationToken.None);
    }

    [Fact]
    public async Task HandleResyncAsync_ReadsTheTokensInBatches()
    {
        var revisions = Enumerable
            .Range(0, TeamChangeNotificationHandler.TeamBatchSize + 1)
            .Select(index => new TeamRevision($"team-{index}", "t1"))
            .ToList();
        SetupRevisions(revisions, []);
        var batchSizes = new List<int>();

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
                x.GetConcurrencyTokensAsync(
                    It.IsAny<IReadOnlyCollection<string>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (IReadOnlyCollection<string> ids, CancellationToken _) => batchSizes.Add(ids.Count)
            )
            .ReturnsAsync(
                (IReadOnlyCollection<string> ids, CancellationToken _) =>
                    (IReadOnlyDictionary<string, string>)
                        ids.ToDictionary(id => id, _ => "t1", StringComparer.OrdinalIgnoreCase)
            )
            .Verifiable();

        await Handler.HandleResyncAsync(CancellationToken.None);

        Assert.Equal([TeamChangeNotificationHandler.TeamBatchSize, 1], batchSizes);
    }

    [Fact]
    public async Task HandleResyncAsync_WhenTheTokensCannotBeRead_ClearsBothCaches()
    {
        SetupRevisions([new TeamRevision("acme", "a1")], []);
        MockStoreManagerFactory
            .Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("The store is unavailable."))
            .Verifiable();
        SetupClear(MockTeamCache);
        SetupClear(MockTenantCache);

        await Handler.HandleResyncAsync(CancellationToken.None);
    }

    [Fact]
    public async Task HandleResyncAsync_WhenReadingTheTokensTimesOut_ClearsBothCaches()
    {
        SetupRevisions([new TeamRevision("acme", "a1")], []);
        MockStoreManagerFactory
            .Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TaskCanceledException())
            .Verifiable();
        SetupClear(MockTeamCache);
        SetupClear(MockTenantCache);

        await Handler.HandleResyncAsync(CancellationToken.None);
    }

    [Fact]
    public async Task HandleResyncAsync_WhenTheTokensCannotBeReadAndTheTeamCacheClearFails_StillClearsTheTenantCache()
    {
        MockTeamCache
            .Setup(x =>
                x.GetRevisionsAsync(It.IsAny<IPropertyBag>(), It.IsAny<CancellationToken>())
            )
            .ThrowsAsync(new InvalidOperationException("The read failed."))
            .Verifiable();
        MockTeamCache
            .Setup(x => x.ClearAsync(It.IsAny<IPropertyBag>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("The clear failed."))
            .Verifiable();
        SetupClear(MockTenantCache);

        await Handler.HandleResyncAsync(CancellationToken.None);
    }

    [Fact]
    public async Task HandleResyncAsync_WhenTheTokensCannotBeReadAndBothClearsFail_LogsAndCompletes()
    {
        SetupRevisions([new TeamRevision("acme", "a1")], []);
        MockStoreManagerFactory
            .Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("The store is unavailable."))
            .Verifiable();
        MockTeamCache
            .Setup(x => x.ClearAsync(It.IsAny<IPropertyBag>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("The team clear failed."))
            .Verifiable();
        MockTenantCache
            .Setup(x => x.ClearAsync(It.IsAny<IPropertyBag>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("The tenant clear failed."))
            .Verifiable();

        await Handler.HandleResyncAsync(CancellationToken.None);
    }

    [Fact]
    public async Task HandleResyncAsync_WhenAnEvictionFails_EvictsTheOtherStaleTeamsAndClearsBothCaches()
    {
        SetupRevisions([new TeamRevision("acme", "a1"), new TeamRevision("globex", "g1")], []);
        SetupStore(
            ids => Assert.Equal(["acme", "globex"], ids),
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["acme"] = "a2",
                ["globex"] = "g2",
            }
        );
        MockTeamCache
            .Setup(x =>
                x.RemoveAsync("acme", It.IsAny<IPropertyBag>(), It.IsAny<CancellationToken>())
            )
            .Returns(() => ValueTask.FromException(new InvalidOperationException("Failed.")))
            .Verifiable();
        MockTenantCache
            .Setup(x =>
                x.RemoveTeamAsync("acme", It.IsAny<IPropertyBag>(), It.IsAny<CancellationToken>())
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        SetupEviction("globex");
        SetupClear(MockTeamCache);
        SetupClear(MockTenantCache);

        await Handler.HandleResyncAsync(CancellationToken.None);
    }

    #endregion

    private void SetupRevisions(
        IReadOnlyCollection<TeamRevision> teamRevisions,
        IReadOnlyCollection<TeamRevision> tenantRevisions
    )
    {
        MockTeamCache
            .Setup(x =>
                x.GetRevisionsAsync(It.IsAny<IPropertyBag>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(teamRevisions)
            .Verifiable();
        MockTenantCache
            .Setup(x =>
                x.GetTeamRevisionsAsync(It.IsAny<IPropertyBag>(), It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(tenantRevisions)
            .Verifiable();
    }

    private void SetupStore(
        Action<IReadOnlyCollection<string>> inspectIds,
        IReadOnlyDictionary<string, string> tokens
    )
    {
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
                x.GetConcurrencyTokensAsync(
                    It.IsAny<IReadOnlyCollection<string>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (IReadOnlyCollection<string> ids, CancellationToken _) =>
                    inspectIds(ids.Order(StringComparer.OrdinalIgnoreCase).ToList())
            )
            .ReturnsAsync(tokens)
            .Verifiable();
    }

    private void SetupEviction(string teamId)
    {
        MockTeamCache
            .Setup(x =>
                x.RemoveAsync(teamId, It.IsAny<IPropertyBag>(), It.IsAny<CancellationToken>())
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        MockTenantCache
            .Setup(x =>
                x.RemoveTeamAsync(teamId, It.IsAny<IPropertyBag>(), It.IsAny<CancellationToken>())
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
    }

    private static void SetupClear(Mock<IOpenIdTeamCache> mockCache) =>
        mockCache
            .Setup(x => x.ClearAsync(It.IsAny<IPropertyBag>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

    private static void SetupClear(Mock<IOpenIdTenantCache> mockCache) =>
        mockCache
            .Setup(x => x.ClearAsync(It.IsAny<IPropertyBag>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
}
