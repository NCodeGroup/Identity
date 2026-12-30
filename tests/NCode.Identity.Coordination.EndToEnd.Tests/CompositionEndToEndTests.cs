// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NCode.Coordination;
using NCode.Identity.Coordination.EndToEnd.Tests.Infrastructure;
using NCode.Identity.Dispatch;
using Xunit;

namespace NCode.Identity.Coordination.EndToEnd.Tests;

/// <summary>
/// Proves that each host's composition starts on the in-process provider and on each networked provider: the provider
/// keeps every guarantee NCode.Identity's needs require, and the host holds a coordination session in its cluster.
/// </summary>
public sealed class CompositionEndToEndTests(ProviderContainersFixture fixture)
    : IClassFixture<ProviderContainersFixture>
{
    private static TimeSpan Timeout { get; } = TimeSpan.FromMinutes(1);

    private static RecordLifetime RecordLifetime { get; } =
        RecordLifetime.ForTimeToLive(new TimeToLive(TimeSpan.FromMinutes(5)));

    /// <summary>
    /// Creates a key for a record of its own, in the host's cluster.
    /// </summary>
    /// <param name="host">The started host.</param>
    /// <returns>The key.</returns>
    private static CoordinationKey CreateRecordKey(IHost host)
    {
        var hostOptions = host
            .Services.GetRequiredService<IOptions<CoordinationHostOptions>>()
            .Value;
        var keyspace = new Keyspace(
            hostOptions.Cluster,
            [.. hostOptions.KeyspaceSegments, "end-to-end"]
        );
        var keyId = Guid.CreateVersion7().ToString("N");
        return keyspace.CreateKey("record", keyId);
    }

    /// <summary>
    /// Builds a host whose coordination <see cref="DefaultRegistration"/> composes on the provider named.
    /// </summary>
    /// <param name="provider">The provider name: <c>in-process</c>, <c>resp</c> or <c>postgresql</c>.</param>
    /// <param name="cluster">The cluster the host joins.</param>
    /// <param name="nodeId">The identifier of the node, or <see langword="null"/> for the machine's name.</param>
    /// <param name="configureServices">
    /// Changes the services the composition registered, or <see langword="null"/> to keep them.
    /// </param>
    /// <returns>The host, not yet started.</returns>
    private IHost BuildHost(
        string provider,
        string cluster,
        string? nodeId = null,
        Action<IServiceCollection>? configureServices = null
    )
    {
        var values = new Dictionary<string, string?>
        {
            [DefaultRegistration.ProviderKey] = provider,
        };
        if (nodeId is not null)
        {
            values["Coordination:Host:NodeId"] = nodeId;
            values["Coordination:Host:Address"] = nodeId;
        }

        if (provider == "resp")
        {
            values["ConnectionStrings:" + DefaultRegistration.ConnectionStringName] =
                fixture.RespConnectionString;
        }
        else if (provider == "postgresql")
        {
            values["ConnectionStrings:" + DefaultRegistration.ConnectionStringName] =
                fixture.PostgreSqlConnectionString;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var settings = new HostApplicationBuilderSettings();
        var builder = Host.CreateEmptyApplicationBuilder(settings);
        builder.Services.AddLogging();
        builder.Services.AddIdentityCoordination(configuration, cluster);
        configureServices?.Invoke(builder.Services);
        return builder.Build();
    }

    #region AddIdentityCoordination Tests

    [Theory]
    [InlineData("in-process", "openid")]
    [InlineData("in-process", "management-console")]
    [InlineData("in-process", "directory")]
    [InlineData("resp", "openid")]
    [InlineData("resp", "management-console")]
    [InlineData("resp", "directory")]
    [InlineData("postgresql", "openid")]
    [InlineData("postgresql", "management-console")]
    [InlineData("postgresql", "directory")]
    public async Task AddIdentityCoordination_Provider_HoldsSession(string provider, string cluster)
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        using var host = BuildHost(provider, cluster);

        await host.StartAsync(cancellation.Token);
        var sessionService = host.Services.GetRequiredService<IHostSessionService>();
        await sessionService.WaitForSessionAsync(cancellation.Token);
        var state = sessionService.State;
        await host.StopAsync(cancellation.Token);

        Assert.Equal(HostSessionState.Active, state);
    }

    #endregion

    #region Dispatch Coordination Tests

    /// <summary>
    /// Wraps the provider's membership service in an <see cref="ObservedMembershipService"/>.
    /// </summary>
    /// <param name="services">The services a host's composition registered.</param>
    private static void ObserveMembership(IServiceCollection services)
    {
        var descriptor = services.Last(service =>
            service.ServiceType == typeof(IMembershipService)
        );
        var innerType = descriptor.ImplementationType;
        Assert.NotNull(innerType);
        services.AddSingleton(provider =>
        {
            var inner = (IMembershipService)ActivatorUtilities.CreateInstance(provider, innerType);
            return new ObservedMembershipService(inner);
        });
        services.AddSingleton<IMembershipService>(provider =>
            provider.GetRequiredService<ObservedMembershipService>()
        );
    }

    private static async ValueTask WaitForMembersAsync(
        IHost host,
        int count,
        CancellationToken cancellationToken
    )
    {
        var hostOptions = host
            .Services.GetRequiredService<IOptions<CoordinationHostOptions>>()
            .Value;
        var keyspace = new Keyspace(hostOptions.Cluster, [.. hostOptions.KeyspaceSegments]);
        var group = keyspace.CreateKey(hostOptions.Group);
        var membership = host.Services.GetRequiredService<IMembershipService>();
        var view = await membership.ReadAsync(group, null, cancellationToken);
        while (view.Members.Length < count)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken);
            view = await membership.ReadAsync(group, null, cancellationToken);
        }
    }

    [Theory]
    [InlineData("resp")]
    [InlineData("postgresql")]
    public async Task DispatchCoordinator_WithTwoNodes_WakesBoundsAndReportsTheDeparture(
        string provider
    )
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        var cluster = $"dispatch-{Guid.NewGuid():N}"[..20];
        using var first = BuildHost(provider, cluster, "node-a");
        using var second = BuildHost(provider, cluster, "node-b", ObserveMembership);
        await first.StartAsync(cancellation.Token);
        await second.StartAsync(cancellation.Token);
        var firstSession = await first
            .Services.GetRequiredService<IHostSessionService>()
            .WaitForSessionAsync(cancellation.Token);
        await second
            .Services.GetRequiredService<IHostSessionService>()
            .WaitForSessionAsync(cancellation.Token);
        var firstCoordinator = first.Services.GetRequiredService<IDispatchCoordinator>();
        var secondCoordinator = second.Services.GetRequiredService<IDispatchCoordinator>();

        var request = new DispatchPermitRequest
        {
            Scope = DispatchPermitScopes.ConcurrencyKey,
            Kind = "sample",
            Key = "https://example.test",
            Limit = 1,
        };
        var held = await firstCoordinator.TryAcquirePermitAsync(request, cancellation.Token);
        var refused = await secondCoordinator.TryAcquirePermitAsync(request, cancellation.Token);
        Assert.NotNull(held);
        await held.DisposeAsync();
        var granted = await secondCoordinator.TryAcquirePermitAsync(request, cancellation.Token);

        var wakes = secondCoordinator.WatchWakesAsync(cancellation.Token);
        await using var wakeEnumerator = wakes.GetAsyncEnumerator(cancellation.Token);
        Assert.True(await wakeEnumerator.MoveNextAsync());
        await firstCoordinator.PublishWakeAsync(cancellation.Token);
        var woken = await wakeEnumerator.MoveNextAsync();

        // The watch reports only a member that leaves after its first view, so the node stops once the group shows both
        // members and the watch handled a view of them.
        await WaitForMembersAsync(second, 2, cancellation.Token);
        var departures = secondCoordinator.WatchDeparturesAsync(cancellation.Token);
        await using var departureEnumerator = departures.GetAsyncEnumerator(cancellation.Token);
        var departed = departureEnumerator.MoveNextAsync().AsTask();

        var membership = second.Services.GetRequiredService<ObservedMembershipService>();
        await membership.FirstViewHandled.WaitAsync(cancellation.Token);
        await first.StopAsync(cancellation.Token);
        var reported = await departed;

        Assert.Null(refused);
        Assert.NotNull(granted);
        Assert.True(woken);
        Assert.True(reported);
        var expectedOwner = CoordinationKeys.ComputeDigest(firstSession.Id.Value);
        Assert.Equal(expectedOwner, departureEnumerator.Current);
        await second.StopAsync(cancellation.Token);
    }

    #endregion

    #region CreateAsync Tests

    [Theory]
    [InlineData("in-process")]
    [InlineData("resp")]
    [InlineData("postgresql")]
    public async Task CreateAsync_ExistingKey_ReturnsConflict(string provider)
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        using var host = BuildHost(provider, "openid");
        await host.StartAsync(cancellation.Token);
        var records = host.Services.GetRequiredService<IRecordService>();
        var key = CreateRecordKey(host);
        await records.CreateAsync(
            key,
            "first"u8.ToArray(),
            RecordLifetime,
            null,
            cancellation.Token
        );

        var duplicate = await records.CreateAsync(
            key,
            "second"u8.ToArray(),
            RecordLifetime,
            null,
            cancellation.Token
        );
        await host.StopAsync(cancellation.Token);

        Assert.Equal(RecordWriteStatus.Conflict, duplicate.Status);
    }

    #endregion

    #region CompareAndDeleteAsync Tests

    [Theory]
    [InlineData("in-process")]
    [InlineData("resp")]
    [InlineData("postgresql")]
    public async Task CompareAndDeleteAsync_StaleRevision_ReturnsConflictAndKeepsTheSwappedValue(
        string provider
    )
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        using var host = BuildHost(provider, "openid");
        await host.StartAsync(cancellation.Token);
        var records = host.Services.GetRequiredService<IRecordService>();
        var key = CreateRecordKey(host);
        var thirdValue = "third"u8.ToArray();
        var created = await records.CreateAsync(
            key,
            "first"u8.ToArray(),
            RecordLifetime,
            null,
            cancellation.Token
        );
        Assert.NotNull(created.Revision);
        var swapped = await records.CompareAndSwapAsync(
            key,
            created.Revision,
            thirdValue,
            RecordLifetime,
            null,
            cancellation.Token
        );
        Assert.NotNull(swapped.Revision);

        var stale = await records.CompareAndDeleteAsync(
            key,
            created.Revision,
            null,
            cancellation.Token
        );
        var kept = await records.ReadAsync(key, null, cancellation.Token);
        var keptValue = kept?.Value.ToArray();
        await host.StopAsync(cancellation.Token);

        Assert.Equal(RecordDeleteStatus.Conflict, stale);
        Assert.NotNull(kept);
        Assert.Equal(swapped.Revision, kept.Revision);
        Assert.Equal(thirdValue, keptValue);
    }

    [Theory]
    [InlineData("in-process")]
    [InlineData("resp")]
    [InlineData("postgresql")]
    public async Task CompareAndDeleteAsync_CurrentRevision_DeletesTheRecord(string provider)
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        using var host = BuildHost(provider, "openid");
        await host.StartAsync(cancellation.Token);
        var records = host.Services.GetRequiredService<IRecordService>();
        var key = CreateRecordKey(host);
        var created = await records.CreateAsync(
            key,
            "first"u8.ToArray(),
            RecordLifetime,
            null,
            cancellation.Token
        );
        Assert.NotNull(created.Revision);

        var deleted = await records.CompareAndDeleteAsync(
            key,
            created.Revision,
            null,
            cancellation.Token
        );
        var gone = await records.ReadAsync(key, null, cancellation.Token);
        await host.StopAsync(cancellation.Token);

        Assert.Equal(RecordDeleteStatus.Deleted, deleted);
        Assert.Null(gone);
    }

    [Theory]
    [InlineData("in-process")]
    [InlineData("resp")]
    [InlineData("postgresql")]
    public async Task CompareAndDeleteAsync_DeletedRecord_ReturnsNotFound(string provider)
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        using var host = BuildHost(provider, "openid");
        await host.StartAsync(cancellation.Token);
        var records = host.Services.GetRequiredService<IRecordService>();
        var key = CreateRecordKey(host);
        var created = await records.CreateAsync(
            key,
            "first"u8.ToArray(),
            RecordLifetime,
            null,
            cancellation.Token
        );
        Assert.NotNull(created.Revision);
        await records.CompareAndDeleteAsync(key, created.Revision, null, cancellation.Token);

        var missing = await records.CompareAndDeleteAsync(
            key,
            created.Revision,
            null,
            cancellation.Token
        );
        await host.StopAsync(cancellation.Token);

        Assert.Equal(RecordDeleteStatus.NotFound, missing);
    }

    #endregion
}
