// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Moq;
using NCode.Coordination;
using NCode.Identity.Coordination.Logging;
using NCode.Identity.Dispatch;
using Xunit;

namespace NCode.Identity.Coordination.Tests;

public class CoordinationDispatchCoordinatorTests : BaseTests
{
    private const string Cluster = "identity-tests";

    private static TimeSpan Timeout { get; } = TimeSpan.FromSeconds(30);

    private static IHost BuildHost()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection([
                KeyValuePair.Create<string, string?>(DefaultRegistration.ProviderKey, "in-process"),
            ])
            .Build();
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Services.AddLogging();
        builder.Services.AddIdentityCoordination(configuration, Cluster);
        return builder.Build();
    }

    private static DispatchPermitRequest CreateRequest(string key, int limit) =>
        new()
        {
            Scope = DispatchPermitScopes.ConcurrencyKey,
            Kind = "sample",
            Key = key,
            Limit = limit,
        };

    private static IAsyncEnumerable<MembershipView> Views(params MembershipView[] views) =>
        views.ToAsyncEnumerable();

    private static MembershipView CreateView(params string[] tokens)
    {
        var keyspace = new Keyspace(Cluster, []);
        var group = keyspace.CreateKey("members");
        var members = tokens.Select(token => new Member(
            new SessionId(keyspace, token),
            token,
            "address"
        ));
        return new MembershipView(group, new Revision(1), members);
    }

    #region Host Tests

    [Fact]
    public async Task GetClaimOwnerAsync_WithAHostSession_NamesTheSessionByItsDigest()
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        using var host = BuildHost();
        await host.StartAsync(cancellation.Token);
        var sessions = host.Services.GetRequiredService<IHostSessionService>();
        var session = await sessions.WaitForSessionAsync(cancellation.Token);
        var coordinator = host.Services.GetRequiredService<IDispatchCoordinator>();

        var owner = await coordinator.GetClaimOwnerAsync(cancellation.Token);

        Assert.Equal(CoordinationDispatchCoordinator.CreateOwner(session.Id), owner);
        Assert.True(owner.Length <= DispatchJobClaim.MaxOwnerLength);
        await host.StopAsync(cancellation.Token);
    }

    [Fact]
    public async Task PublishWakeAsync_WhenWatched_YieldsAWake()
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        using var host = BuildHost();
        await host.StartAsync(cancellation.Token);
        var coordinator = host.Services.GetRequiredService<IDispatchCoordinator>();
        var wakes = coordinator.WatchWakesAsync(cancellation.Token);
        await using var enumerator = wakes.GetAsyncEnumerator(cancellation.Token);

        // The provider sends a resync first, which wakes a drainer too.
        Assert.True(await enumerator.MoveNextAsync());
        await coordinator.PublishWakeAsync(cancellation.Token);
        var woken = await enumerator.MoveNextAsync();

        Assert.True(woken);
        await host.StopAsync(cancellation.Token);
    }

    [Fact]
    public async Task TryClaimPassAsync_WhenTheWindowIsClaimedTwice_GivesThePassToOnlyTheFirst()
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        using var host = BuildHost();
        await host.StartAsync(cancellation.Token);
        await host
            .Services.GetRequiredService<IHostSessionService>()
            .WaitForSessionAsync(cancellation.Token);
        var coordinator = host.Services.GetRequiredService<IDispatchCoordinator>();
        var now = DateTimeOffset.UtcNow;
        var interval = TimeSpan.FromHours(1);

        var first = await coordinator.TryClaimPassAsync(
            "sample-pass",
            interval,
            now,
            cancellation.Token
        );
        var second = await coordinator.TryClaimPassAsync(
            "sample-pass",
            interval,
            now,
            cancellation.Token
        );
        var other = await coordinator.TryClaimPassAsync(
            "other-pass",
            interval,
            now,
            cancellation.Token
        );

        Assert.True(first);
        Assert.False(second);
        Assert.True(other);
        await host.StopAsync(cancellation.Token);
    }

    [Fact]
    public async Task TryAcquirePermitAsync_WhenTheLimitIsReached_ReturnsNullUntilAPermitIsReleased()
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        using var host = BuildHost();
        await host.StartAsync(cancellation.Token);
        await host
            .Services.GetRequiredService<IHostSessionService>()
            .WaitForSessionAsync(cancellation.Token);
        var coordinator = host.Services.GetRequiredService<IDispatchCoordinator>();
        var request = CreateRequest("https://example.test", limit: 2);

        var first = await coordinator.TryAcquirePermitAsync(request, cancellation.Token);
        var second = await coordinator.TryAcquirePermitAsync(request, cancellation.Token);
        var third = await coordinator.TryAcquirePermitAsync(request, cancellation.Token);
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Null(third);

        await first.DisposeAsync();
        var fourth = await coordinator.TryAcquirePermitAsync(request, cancellation.Token);

        Assert.NotNull(fourth);
        await host.StopAsync(cancellation.Token);
    }

    [Fact]
    public async Task TryAcquirePermitAsync_ForDifferentKeys_BoundsEachKeyOnItsOwn()
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        using var host = BuildHost();
        await host.StartAsync(cancellation.Token);
        await host
            .Services.GetRequiredService<IHostSessionService>()
            .WaitForSessionAsync(cancellation.Token);
        var coordinator = host.Services.GetRequiredService<IDispatchCoordinator>();

        var a = await coordinator.TryAcquirePermitAsync(
            CreateRequest("a", limit: 1),
            cancellation.Token
        );
        var b = await coordinator.TryAcquirePermitAsync(
            CreateRequest("b", limit: 1),
            cancellation.Token
        );

        Assert.NotNull(a);
        Assert.NotNull(b);
        await host.StopAsync(cancellation.Token);
    }

    #endregion

    #region Unit Tests

    private CoordinationDispatchCoordinator CreateCoordinator(
        IMembershipService membership,
        Mock<IHostSessionService> mockSessions,
        INotificationService? notifications = null,
        ISemaphoreService? semaphores = null
    )
    {
        var mockNotifications = CreateStrictMock<INotificationService>();
        var mockSemaphores = CreateStrictMock<ISemaphoreService>();
        var mockClaims = CreateStrictMock<IClaimService>();
        var options = new CoordinationHostOptions { Cluster = Cluster };
        return new CoordinationDispatchCoordinator(
            notifications ?? mockNotifications.Object,
            membership,
            semaphores ?? mockSemaphores.Object,
            mockSessions.Object,
            mockClaims.Object,
            Options.Create(options),
            TimeProvider.System,
            new Random(1),
            Logger
        );
    }

    private FakeLogger<CoordinationDispatchCoordinator> Logger { get; } = new();

    [Fact]
    public async Task WatchDeparturesAsync_WhenAMemberLeaves_YieldsItsOwner()
    {
        var mockMembership = CreateStrictMock<IMembershipService>();
        mockMembership
            .Setup(x =>
                x.WatchAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<OperationOptions>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(Views(CreateView("a", "b"), CreateView("a", "b"), CreateView("b")))
            .Verifiable();
        var coordinator = CreateCoordinator(
            mockMembership.Object,
            CreateStrictMock<IHostSessionService>()
        );

        var departed = new List<string>();
        await foreach (var owner in coordinator.WatchDeparturesAsync(CancellationToken.None))
        {
            departed.Add(owner);
        }

        var keyspace = new Keyspace(Cluster, []);
        var expected = CoordinationDispatchCoordinator.CreateOwner(new SessionId(keyspace, "a"));
        Assert.Equal([expected], departed);
    }

    [Fact]
    public async Task WatchDeparturesAsync_WhenNobodyLeaves_YieldsNothing()
    {
        var mockMembership = CreateStrictMock<IMembershipService>();
        mockMembership
            .Setup(x =>
                x.WatchAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<OperationOptions>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(Views(CreateView("a"), CreateView("a", "b")))
            .Verifiable();
        var coordinator = CreateCoordinator(
            mockMembership.Object,
            CreateStrictMock<IHostSessionService>()
        );

        var departed = new List<string>();
        await foreach (var owner in coordinator.WatchDeparturesAsync(CancellationToken.None))
        {
            departed.Add(owner);
        }

        Assert.Empty(departed);
    }

    [Fact]
    public async Task GetClaimOwnerAsync_WithoutAHostSession_NamesTheNodeByAStableOwner()
    {
        var mockMembership = CreateStrictMock<IMembershipService>();
        var mockSessions = CreateStrictMock<IHostSessionService>();
        mockSessions.SetupGet(x => x.Current).Returns((HostSession?)null).Verifiable();
        var coordinator = CreateCoordinator(mockMembership.Object, mockSessions);

        var first = await coordinator.GetClaimOwnerAsync(CancellationToken.None);
        var second = await coordinator.GetClaimOwnerAsync(CancellationToken.None);

        Assert.Equal(first, second);
        Assert.True(first.Length <= DispatchJobClaim.MaxOwnerLength);
    }

    [Fact]
    public async Task TryAcquirePermitAsync_WithoutAHostSession_Throws()
    {
        var mockMembership = CreateStrictMock<IMembershipService>();
        var mockSessions = CreateStrictMock<IHostSessionService>();
        mockSessions.SetupGet(x => x.Current).Returns((HostSession?)null).Verifiable();
        var coordinator = CreateCoordinator(mockMembership.Object, mockSessions);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await coordinator.TryAcquirePermitAsync(CreateRequest("a", 1), CancellationToken.None)
        );
    }

    [Fact]
    public async Task PublishWakeAsync_WhenThePublishFails_LogsItAndCompletes()
    {
        var mockNotifications = CreateStrictMock<INotificationService>();
        mockNotifications
            .Setup(x =>
                x.PublishAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<OperationOptions>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new InvalidOperationException("provider down"))
            .Verifiable();
        var coordinator = CreateCoordinator(
            CreateStrictMock<IMembershipService>().Object,
            CreateStrictMock<IHostSessionService>(),
            mockNotifications.Object
        );

        await coordinator.PublishWakeAsync(CancellationToken.None);

        var record = Assert.Single(Logger.Collector.GetSnapshot());
        Assert.Equal(EventIds.DispatchWakeNotPublished, record.Id.Id);
    }

    [Fact]
    public async Task PublishWakeAsync_WhenThePublishIsCancelled_LogsItAndCompletes()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var mockNotifications = CreateStrictMock<INotificationService>();
        mockNotifications
            .Setup(x =>
                x.PublishAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<OperationOptions>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new OperationCanceledException(cancellation.Token))
            .Verifiable();
        var coordinator = CreateCoordinator(
            CreateStrictMock<IMembershipService>().Object,
            CreateStrictMock<IHostSessionService>(),
            mockNotifications.Object
        );

        await coordinator.PublishWakeAsync(cancellation.Token);

        Assert.Single(Logger.Collector.GetSnapshot());
    }

    [Fact]
    public async Task TryAcquirePermitAsync_WhenTheReleaseFails_FreesTheSlotForTheNextPermit()
    {
        var keyspace = new Keyspace(Cluster, []);
        var session = new HostSession(
            new SessionId(keyspace, "session"),
            new Member(new SessionId(keyspace, "session"), "node", "address"),
            CancellationToken.None
        );
        var mockSessions = CreateStrictMock<IHostSessionService>();
        mockSessions.SetupGet(x => x.Current).Returns(session).Verifiable();
        var grants = new List<SemaphoreGrant>();
        var mockSemaphores = CreateStrictMock<ISemaphoreService>();
        mockSemaphores
            .Setup(x =>
                x.TryAcquireAsync(
                    It.IsAny<CoordinationKey>(),
                    1,
                    It.IsAny<LeaseTerms>(),
                    It.IsAny<OperationOptions>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                (
                    CoordinationKey key,
                    int _,
                    LeaseTerms terms,
                    OperationOptions _,
                    CancellationToken _
                ) =>
                {
                    var grant = new SemaphoreGrant(
                        key,
                        0,
                        new FencingToken(1),
                        new OwnerToken("owner"),
                        terms
                    );
                    grants.Add(grant);
                    return SemaphoreAcquireResult.Acquired(grant);
                }
            )
            .Verifiable(Times.Exactly(2));
        mockSemaphores
            .Setup(x =>
                x.ReleaseAsync(
                    It.IsAny<SemaphoreGrant>(),
                    It.IsAny<OperationOptions>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new InvalidOperationException("provider down"))
            .Verifiable();
        var coordinator = CreateCoordinator(
            CreateStrictMock<IMembershipService>().Object,
            mockSessions,
            semaphores: mockSemaphores.Object
        );
        var request = CreateRequest("a", limit: 1);
        var first = await coordinator.TryAcquirePermitAsync(request, CancellationToken.None);
        Assert.NotNull(first);
        Assert.Null(await coordinator.TryAcquirePermitAsync(request, CancellationToken.None));

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await first.DisposeAsync());
        var second = await coordinator.TryAcquirePermitAsync(request, CancellationToken.None);

        Assert.NotNull(second);
        Assert.Equal(2, grants.Count);
    }

    #endregion
}
