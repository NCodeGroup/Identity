// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NCode.Identity.Dispatch;
using NCode.Identity.OpenId.Host.Database.EndToEnd.Tests.Infrastructure;
using NCode.Identity.OpenId.Persistence.EntityFramework;
using NCode.Identity.OpenId.Persistence.EntityFramework.Core;
using NCode.Identity.OpenId.Persistence.EntityFramework.Dispatch;
using NCode.Identity.OpenId.Persistence.Tenants;
using NCode.Identity.Persistence.Stores;
using Npgsql;
using Xunit;

namespace NCode.Identity.OpenId.Host.Database.EndToEnd.Tests;

/// <summary>
/// Proves on a real Postgres database that the outbox dispatcher's claim statement hands each due job to one drainer at
/// a time, that an expired claim is taken again and a stale claim token changes nothing, and that the drainer retries a
/// failing job and parks it after its last attempt or when its payload does not unprotect. Each test registers a kind
/// of its own, so the tests that share the container never claim each other's rows.
/// </summary>
// See ADR-1558.
[Collection(PostgresCollection.Name)]
public sealed class DispatchJobOutboxEndToEndTests(PostgresFixture fixture)
{
    private const string PendingState = "pending";
    private const string DeliveredState = "delivered";
    private const string ParkedState = "parked";

    private static TimeSpan PollDelay { get; } = TimeSpan.FromMilliseconds(100);
    private static TimeSpan WaitLimit { get; } = TimeSpan.FromSeconds(30);

    // Longer than any test takes, so a claim ends only when ExpireClaimsAsync ends it.
    private static TimeSpan ClaimDuration { get; } = TimeSpan.FromMinutes(5);

    #region ClaimAsync Tests

    [Fact]
    public async Task ClaimAsync_FromTwoDrainersAtOnce_ClaimsEachRowOnce()
    {
        var kind = CreateKind();
        await using var serviceProvider = CreateServiceProvider(kind, new HandlerProbe(), false);
        var storeManagerFactory = serviceProvider.GetRequiredService<IStoreManagerFactory>();
        var jobIds = await AddJobsAsync(storeManagerFactory, kind, 20, CancellationToken.None);
        await using var firstManager = await storeManagerFactory.CreateAsync(
            CancellationToken.None
        );
        await using var secondManager = await storeManagerFactory.CreateAsync(
            CancellationToken.None
        );
        var firstStore = firstManager.GetStore<IDispatchJobStore>();
        var secondStore = secondManager.GetStore<IDispatchJobStore>();

        var firstTask = firstStore
            .ClaimAsync(CreateClaim(kind, "first", Guid.NewGuid(), 20), CancellationToken.None)
            .AsTask();
        var secondTask = secondStore
            .ClaimAsync(CreateClaim(kind, "second", Guid.NewGuid(), 20), CancellationToken.None)
            .AsTask();
        var claims = await Task.WhenAll(firstTask, secondTask);

        var firstIds = claims[0].Select(x => x.Job.Id).ToHashSet();
        var secondIds = claims[1].Select(x => x.Job.Id).ToHashSet();
        Assert.Empty(firstIds.Intersect(secondIds));
        Assert.Equal(jobIds.Order(), firstIds.Union(secondIds).Order());
    }

    [Fact]
    public async Task ClaimAsync_AfterTheClaimExpires_ClaimsTheRowAgain()
    {
        var kind = CreateKind();
        await using var serviceProvider = CreateServiceProvider(kind, new HandlerProbe(), false);
        var storeManagerFactory = serviceProvider.GetRequiredService<IStoreManagerFactory>();
        var jobIds = await AddJobsAsync(storeManagerFactory, kind, 1, CancellationToken.None);
        await using var storeManager = await storeManagerFactory.CreateAsync(
            CancellationToken.None
        );
        var store = storeManager.GetStore<IDispatchJobStore>();
        var firstClaim = await store.ClaimAsync(
            CreateClaim(kind, "first", Guid.NewGuid(), 10),
            CancellationToken.None
        );

        var immediateClaim = await store.ClaimAsync(
            CreateClaim(kind, "second", Guid.NewGuid(), 10),
            CancellationToken.None
        );
        await ExpireClaimsAsync(kind, CancellationToken.None);
        var laterClaim = await store.ClaimAsync(
            CreateClaim(kind, "second", Guid.NewGuid(), 10),
            CancellationToken.None
        );

        Assert.Equal(1, Assert.Single(firstClaim).Attempt);
        Assert.Empty(immediateClaim);
        var reclaimed = Assert.Single(laterClaim);
        Assert.Equal(jobIds[0], reclaimed.Job.Id);
        Assert.Equal(2, reclaimed.Attempt);
    }

    #endregion

    #region ReleaseOwnerAsync Tests

    [Fact]
    public async Task ReleaseOwnerAsync_ReleasesTheClaimsOfThatOwnerOnly()
    {
        var kind = CreateKind();
        await using var serviceProvider = CreateServiceProvider(kind, new HandlerProbe(), false);
        var storeManagerFactory = serviceProvider.GetRequiredService<IStoreManagerFactory>();
        var jobIds = await AddJobsAsync(storeManagerFactory, kind, 2, CancellationToken.None);
        await using var storeManager = await storeManagerFactory.CreateAsync(
            CancellationToken.None
        );
        var store = storeManager.GetStore<IDispatchJobStore>();
        // The owner is unique, because a release reaches every claim an owner holds, whichever kind it is on.
        var owner = $"first-{Guid.NewGuid():N}";
        var firstClaim = await store.ClaimAsync(
            CreateClaim(kind, owner, Guid.NewGuid(), 1),
            CancellationToken.None
        );
        var secondClaim = await store.ClaimAsync(
            CreateClaim(kind, "second", Guid.NewGuid(), 1),
            CancellationToken.None
        );

        var released = await store.ReleaseOwnerAsync(owner, CancellationToken.None);
        var laterClaim = await store.ClaimAsync(
            CreateClaim(kind, "third", Guid.NewGuid(), 10),
            CancellationToken.None
        );

        Assert.Equal(1, released);
        var firstJob = Assert.Single(firstClaim);
        Assert.NotEqual(Assert.Single(secondClaim).Job.Id, firstJob.Job.Id);
        var reclaimed = Assert.Single(laterClaim);
        Assert.Equal(firstJob.Job.Id, reclaimed.Job.Id);
        Assert.Equal(2, reclaimed.Attempt);
        Assert.Equal(2, jobIds.Length);
    }

    #endregion

    #region DeferAsync Tests

    [Fact]
    public async Task DeferAsync_ReleasesTheClaimWithoutSpendingTheAttempt()
    {
        var kind = CreateKind();
        await using var serviceProvider = CreateServiceProvider(kind, new HandlerProbe(), false);
        var storeManagerFactory = serviceProvider.GetRequiredService<IStoreManagerFactory>();
        var jobIds = await AddJobsAsync(storeManagerFactory, kind, 1, CancellationToken.None);
        await using var storeManager = await storeManagerFactory.CreateAsync(
            CancellationToken.None
        );
        var store = storeManager.GetStore<IDispatchJobStore>();
        var token = Guid.NewGuid();
        await store.ClaimAsync(CreateClaim(kind, "first", token, 10), CancellationToken.None);

        var stale = await store.DeferAsync(
            jobIds[0],
            Guid.NewGuid(),
            TimeSpan.Zero,
            CancellationToken.None
        );
        var deferred = await store.DeferAsync(
            jobIds[0],
            token,
            TimeSpan.Zero,
            CancellationToken.None
        );
        var laterClaim = await store.ClaimAsync(
            CreateClaim(kind, "second", Guid.NewGuid(), 10),
            CancellationToken.None
        );

        Assert.False(stale);
        Assert.True(deferred);
        Assert.Equal(1, Assert.Single(laterClaim).Attempt);
    }

    [Fact]
    public async Task DeferAsync_WithADelay_LeavesTheJobUnclaimedUntilItIsDue()
    {
        var kind = CreateKind();
        await using var serviceProvider = CreateServiceProvider(kind, new HandlerProbe(), false);
        var storeManagerFactory = serviceProvider.GetRequiredService<IStoreManagerFactory>();
        var jobIds = await AddJobsAsync(storeManagerFactory, kind, 1, CancellationToken.None);
        await using var storeManager = await storeManagerFactory.CreateAsync(
            CancellationToken.None
        );
        var store = storeManager.GetStore<IDispatchJobStore>();
        var token = Guid.NewGuid();
        await store.ClaimAsync(CreateClaim(kind, "first", token, 10), CancellationToken.None);

        await store.DeferAsync(jobIds[0], token, TimeSpan.FromMinutes(5), CancellationToken.None);
        var laterClaim = await store.ClaimAsync(
            CreateClaim(kind, "second", Guid.NewGuid(), 10),
            CancellationToken.None
        );

        Assert.Empty(laterClaim);
    }

    #endregion

    #region Wake Tests

    [Fact]
    public async Task SaveChangesAsync_WithAnAddedJob_PublishesAWakeAfterTheCommit()
    {
        var kind = CreateKind();
        var coordinator = new WakeCounter();
        await using var serviceProvider = CreateServiceProvider(
            kind,
            new HandlerProbe(),
            false,
            coordinator
        );
        var storeManagerFactory = serviceProvider.GetRequiredService<IStoreManagerFactory>();

        await AddJobsAsync(storeManagerFactory, kind, 3, CancellationToken.None);

        Assert.Equal(1, coordinator.Wakes);
    }

    [Fact]
    public async Task SaveChangesAsync_WhenTheSaveFails_PublishesNoWakeAndForgetsTheSave()
    {
        var kind = CreateKind();
        var coordinator = new WakeCounter();
        await using var serviceProvider = CreateServiceProvider(
            kind,
            new HandlerProbe(),
            false,
            coordinator
        );
        var storeManagerFactory = serviceProvider.GetRequiredService<IStoreManagerFactory>();
        var existing = await AddJobsAsync(storeManagerFactory, kind, 1, CancellationToken.None);
        var wakesBefore = coordinator.Wakes;
        await using (var failing = await storeManagerFactory.CreateAsync(CancellationToken.None))
        {
            var store = failing.GetStore<IDispatchJobStore>();
            // The key is taken by a committed row, so the save fails at the database.
            await store.AddAsync(CreateRecord(kind, existing[0]), CancellationToken.None);
            await Assert.ThrowsAnyAsync<Exception>(async () =>
                await failing.SaveChangesAsync(CancellationToken.None)
            );
        }

        Assert.Equal(wakesBefore, coordinator.Wakes);
        await AddJobsAsync(storeManagerFactory, kind, 1, CancellationToken.None);
        Assert.Equal(wakesBefore + 1, coordinator.Wakes);
    }

    [Fact]
    public async Task SaveChangesAsync_WithoutAnAddedJob_PublishesNoWake()
    {
        var kind = CreateKind();
        var coordinator = new WakeCounter();
        await using var serviceProvider = CreateServiceProvider(
            kind,
            new HandlerProbe(),
            false,
            coordinator
        );
        var storeManagerFactory = serviceProvider.GetRequiredService<IStoreManagerFactory>();
        var jobIds = await AddJobsAsync(storeManagerFactory, kind, 1, CancellationToken.None);
        var wakesAfterAdd = coordinator.Wakes;
        await using var storeManager = await storeManagerFactory.CreateAsync(
            CancellationToken.None
        );
        var store = storeManager.GetStore<IDispatchJobStore>();
        await store.ClaimAsync(
            CreateClaim(kind, "first", Guid.NewGuid(), 1),
            CancellationToken.None
        );
        await store.CompleteAsync(jobIds[0], Guid.NewGuid(), CancellationToken.None);

        await storeManager.SaveChangesAsync(CancellationToken.None);

        Assert.Equal(wakesAfterAdd, coordinator.Wakes);
    }

    #endregion

    #region CompleteAsync Tests

    [Fact]
    public async Task CompleteAsync_WithAStaleClaimToken_ChangesNothing()
    {
        var kind = CreateKind();
        await using var serviceProvider = CreateServiceProvider(kind, new HandlerProbe(), false);
        var storeManagerFactory = serviceProvider.GetRequiredService<IStoreManagerFactory>();
        var jobIds = await AddJobsAsync(storeManagerFactory, kind, 1, CancellationToken.None);
        await using var storeManager = await storeManagerFactory.CreateAsync(
            CancellationToken.None
        );
        var store = storeManager.GetStore<IDispatchJobStore>();
        var staleToken = Guid.NewGuid();
        var currentToken = Guid.NewGuid();
        await store.ClaimAsync(CreateClaim(kind, "first", staleToken, 10), CancellationToken.None);
        await ExpireClaimsAsync(kind, CancellationToken.None);
        await store.ClaimAsync(
            CreateClaim(kind, "second", currentToken, 10),
            CancellationToken.None
        );

        var staleResult = await store.CompleteAsync(jobIds[0], staleToken, CancellationToken.None);
        var rowAfterStale = Assert.Single(await ReadRowsAsync(kind, CancellationToken.None));
        var currentResult = await store.CompleteAsync(
            jobIds[0],
            currentToken,
            CancellationToken.None
        );
        var rowAfterCurrent = Assert.Single(await ReadRowsAsync(kind, CancellationToken.None));

        Assert.False(staleResult);
        Assert.Equal(PendingState, rowAfterStale.State);
        Assert.True(currentResult);
        Assert.Equal(DeliveredState, rowAfterCurrent.State);
        Assert.Null(rowAfterCurrent.ProtectedPayload);
    }

    #endregion

    #region GetBacklogAsync Tests

    [Fact]
    public async Task GetBacklogAsync_AfterJobsAreAddedAndOneIsParked_CountsThemAndAgesTheOldest()
    {
        var kind = CreateKind();
        await using var serviceProvider = CreateServiceProvider(kind, new HandlerProbe(), false);
        var storeManagerFactory = serviceProvider.GetRequiredService<IStoreManagerFactory>();
        await using var storeManager = await storeManagerFactory.CreateAsync(
            CancellationToken.None
        );
        var store = storeManager.GetStore<IDispatchJobStore>();
        var before = await store.GetBacklogAsync(CancellationToken.None);
        var jobIds = await AddJobsAsync(storeManagerFactory, kind, 3, CancellationToken.None);
        await ExecuteOwnerSqlAsync(
            """UPDATE "DispatchJobs" SET "CreatedWhen" = now() - interval '2 hours' WHERE "Id" = @id""",
            [("id", jobIds[0])],
            CancellationToken.None
        );

        var afterAdd = await store.GetBacklogAsync(CancellationToken.None);
        var claims = await store.ClaimAsync(
            CreateClaim(kind, "first", Guid.NewGuid(), 10),
            CancellationToken.None
        );
        var parkedJob = claims[0];
        var failure = new DispatchJobFailure { ExceptionType = "Test", EventId = 1 };
        await store.ParkAsync(
            parkedJob.Job.Id,
            parkedJob.ClaimToken,
            failure,
            CancellationToken.None
        );
        var afterPark = await store.GetBacklogAsync(CancellationToken.None);

        Assert.Equal(before.Pending + 3, afterAdd.Pending);
        Assert.Equal(before.Parked, afterAdd.Parked);
        Assert.NotNull(afterAdd.OldestPendingAge);
        Assert.True(afterAdd.OldestPendingAge >= TimeSpan.FromMinutes(119));
        Assert.Equal(before.Pending + 2, afterPark.Pending);
        Assert.Equal(before.Parked + 1, afterPark.Parked);
    }

    #endregion

    #region PruneDeliveredAsync Tests

    [Fact]
    public async Task PruneDeliveredAsync_WithAnOldDeliveredJob_DeletesItInBatchesAndKeepsTheRest()
    {
        var kind = CreateKind();
        await using var serviceProvider = CreateServiceProvider(kind, new HandlerProbe(), false);
        var storeManagerFactory = serviceProvider.GetRequiredService<IStoreManagerFactory>();
        await AddJobsAsync(storeManagerFactory, kind, 4, CancellationToken.None);
        await using var storeManager = await storeManagerFactory.CreateAsync(
            CancellationToken.None
        );
        var store = storeManager.GetStore<IDispatchJobStore>();
        var claimed = await store.ClaimAsync(
            CreateClaim(kind, "first", Guid.NewGuid(), 4),
            CancellationToken.None
        );
        foreach (var job in claimed.Take(3))
        {
            await store.CompleteAsync(job.Job.Id, job.ClaimToken, CancellationToken.None);
        }

        // Two of the three delivered jobs are older than the retention; the fourth job is still pending.
        await ExecuteOwnerSqlAsync(
            """
            UPDATE "DispatchJobs" SET "CompletedWhen" = now() - interval '10 days'
            WHERE "Id" IN (@first, @second)
            """,
            [("first", claimed[0].Job.Id), ("second", claimed[1].Job.Id)],
            CancellationToken.None
        );

        var retention = TimeSpan.FromDays(7);
        var firstBatch = await store.PruneDeliveredAsync(retention, 1, CancellationToken.None);
        var secondBatch = await store.PruneDeliveredAsync(retention, 10, CancellationToken.None);
        var thirdBatch = await store.PruneDeliveredAsync(retention, 10, CancellationToken.None);
        var rows = await ReadRowsAsync(kind, CancellationToken.None);

        Assert.Equal(1, firstBatch);
        Assert.Equal(1, secondBatch);
        Assert.Equal(0, thirdBatch);
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, row => row.State == DeliveredState);
        Assert.Contains(rows, row => row.State == PendingState);
    }

    #endregion

    #region Parked Job Tests

    [Fact]
    public async Task GetParkedPageAsync_ListsOnlyParkedJobsWithTheirFailureAndAcrossPages()
    {
        var kind = CreateKind();
        await using var serviceProvider = CreateServiceProvider(kind, new HandlerProbe(), false);
        var storeManagerFactory = serviceProvider.GetRequiredService<IStoreManagerFactory>();
        var jobIds = await AddJobsAsync(storeManagerFactory, kind, 3, CancellationToken.None);
        await using var storeManager = await storeManagerFactory.CreateAsync(
            CancellationToken.None
        );
        var store = storeManager.GetStore<IDispatchJobStore>();
        var token = Guid.NewGuid();
        await store.ClaimAsync(CreateClaim(kind, "owner", token, 10), CancellationToken.None);
        var failure = new DispatchJobFailure
        {
            ExceptionType = "System.InvalidOperationException",
            EventId = 42,
        };
        await store.ParkAsync(jobIds[0], token, failure, CancellationToken.None);
        await store.ParkAsync(jobIds[2], token, failure, CancellationToken.None);

        var listed = await ListParkedAsync(store, jobIds, 1, CancellationToken.None);

        // Identifiers minted in the same millisecond sort in no fixed order, so both sides are sorted.
        Guid[] parkedIds = [jobIds[0], jobIds[2]];
        Assert.Equal(parkedIds.Order(), listed.Select(x => x.Id).Order());
        Assert.All(
            listed,
            job =>
            {
                Assert.Equal(kind, job.Kind);
                Assert.Equal(1, job.Attempts);
                Assert.Equal(failure, job.LastFailure);
            }
        );
    }

    [Fact]
    public async Task RetryParkedAsync_WhenTheJobIsParked_ReturnsTheJobToPendingWithItsAttemptsReset()
    {
        var kind = CreateKind();
        await using var serviceProvider = CreateServiceProvider(kind, new HandlerProbe(), false);
        var storeManagerFactory = serviceProvider.GetRequiredService<IStoreManagerFactory>();
        await using var storeManager = await storeManagerFactory.CreateAsync(
            CancellationToken.None
        );
        var store = storeManager.GetStore<IDispatchJobStore>();
        var jobId = await ParkOneJobAsync(storeManagerFactory, store, kind, CancellationToken.None);

        var retried = await store.RetryParkedAsync(jobId, CancellationToken.None);

        var row = Assert.Single(await ReadRowsAsync(kind, CancellationToken.None));
        Assert.True(retried);
        Assert.Equal(PendingState, row.State);
        Assert.Equal(0, row.Attempts);
        Assert.NotNull(row.ProtectedPayload);
    }

    [Fact]
    public async Task RetryParkedAsync_WhenTheJobIsParked_MakesTheJobDueForTheNextClaim()
    {
        var kind = CreateKind();
        await using var serviceProvider = CreateServiceProvider(kind, new HandlerProbe(), false);
        var storeManagerFactory = serviceProvider.GetRequiredService<IStoreManagerFactory>();
        await using var storeManager = await storeManagerFactory.CreateAsync(
            CancellationToken.None
        );
        var store = storeManager.GetStore<IDispatchJobStore>();
        var jobId = await ParkOneJobAsync(storeManagerFactory, store, kind, CancellationToken.None);
        await store.RetryParkedAsync(jobId, CancellationToken.None);

        var claimed = await store.ClaimAsync(
            CreateClaim(kind, "owner", Guid.NewGuid(), 10),
            CancellationToken.None
        );

        var claimedJob = Assert.Single(claimed);
        Assert.Equal(jobId, claimedJob.Job.Id);
        Assert.Equal(1, claimedJob.Attempt);
    }

    [Fact]
    public async Task RetryParkedAsync_WhenTheJobIsParked_PublishesAWake()
    {
        var kind = CreateKind();
        var coordinator = new WakeCounter();
        await using var serviceProvider = CreateServiceProvider(
            kind,
            new HandlerProbe(),
            false,
            coordinator
        );
        var storeManagerFactory = serviceProvider.GetRequiredService<IStoreManagerFactory>();
        await using var storeManager = await storeManagerFactory.CreateAsync(
            CancellationToken.None
        );
        var store = storeManager.GetStore<IDispatchJobStore>();
        var jobId = await ParkOneJobAsync(storeManagerFactory, store, kind, CancellationToken.None);
        var wakesBefore = coordinator.Wakes;

        await store.RetryParkedAsync(jobId, CancellationToken.None);

        Assert.Equal(wakesBefore + 1, coordinator.Wakes);
    }

    [Fact]
    public async Task RetryParkedAsync_WhenTheJobIsAlreadyPending_ReturnsFalseAndChangesNothing()
    {
        var kind = CreateKind();
        await using var serviceProvider = CreateServiceProvider(kind, new HandlerProbe(), false);
        var storeManagerFactory = serviceProvider.GetRequiredService<IStoreManagerFactory>();
        await using var storeManager = await storeManagerFactory.CreateAsync(
            CancellationToken.None
        );
        var store = storeManager.GetStore<IDispatchJobStore>();
        var jobId = await ParkOneJobAsync(storeManagerFactory, store, kind, CancellationToken.None);
        await store.RetryParkedAsync(jobId, CancellationToken.None);

        var retriedAgain = await store.RetryParkedAsync(jobId, CancellationToken.None);

        Assert.False(retriedAgain);
        var row = Assert.Single(await ReadRowsAsync(kind, CancellationToken.None));
        Assert.Equal(PendingState, row.State);
    }

    [Fact]
    public async Task RetryParkedAsync_WhenNoJobHasTheIdentifier_ReturnsFalse()
    {
        var kind = CreateKind();
        await using var serviceProvider = CreateServiceProvider(kind, new HandlerProbe(), false);
        var storeManagerFactory = serviceProvider.GetRequiredService<IStoreManagerFactory>();
        await using var storeManager = await storeManagerFactory.CreateAsync(
            CancellationToken.None
        );
        var store = storeManager.GetStore<IDispatchJobStore>();

        var retried = await store.RetryParkedAsync(Guid.CreateVersion7(), CancellationToken.None);

        Assert.False(retried);
    }

    [Fact]
    public async Task DiscardParkedAsync_WhenTheJobIsParked_DeletesTheJobAndItsPayload()
    {
        var kind = CreateKind();
        await using var serviceProvider = CreateServiceProvider(kind, new HandlerProbe(), false);
        var storeManagerFactory = serviceProvider.GetRequiredService<IStoreManagerFactory>();
        await using var storeManager = await storeManagerFactory.CreateAsync(
            CancellationToken.None
        );
        var store = storeManager.GetStore<IDispatchJobStore>();
        var jobId = await ParkOneJobAsync(storeManagerFactory, store, kind, CancellationToken.None);

        var discarded = await store.DiscardParkedAsync(jobId, CancellationToken.None);

        Assert.True(discarded);
        Assert.Empty(await ReadRowsAsync(kind, CancellationToken.None));
    }

    [Fact]
    public async Task DiscardParkedAsync_WhenTheJobIsAlreadyDiscarded_ReturnsFalse()
    {
        var kind = CreateKind();
        await using var serviceProvider = CreateServiceProvider(kind, new HandlerProbe(), false);
        var storeManagerFactory = serviceProvider.GetRequiredService<IStoreManagerFactory>();
        await using var storeManager = await storeManagerFactory.CreateAsync(
            CancellationToken.None
        );
        var store = storeManager.GetStore<IDispatchJobStore>();
        var jobId = await ParkOneJobAsync(storeManagerFactory, store, kind, CancellationToken.None);
        await store.DiscardParkedAsync(jobId, CancellationToken.None);

        var discardedAgain = await store.DiscardParkedAsync(jobId, CancellationToken.None);

        Assert.False(discardedAgain);
    }

    [Fact]
    public async Task DiscardParkedAsync_WhenTheJobIsPending_ReturnsFalseAndKeepsTheJob()
    {
        var kind = CreateKind();
        await using var serviceProvider = CreateServiceProvider(kind, new HandlerProbe(), false);
        var storeManagerFactory = serviceProvider.GetRequiredService<IStoreManagerFactory>();
        var jobIds = await AddJobsAsync(storeManagerFactory, kind, 1, CancellationToken.None);
        await using var storeManager = await storeManagerFactory.CreateAsync(
            CancellationToken.None
        );
        var store = storeManager.GetStore<IDispatchJobStore>();

        var discarded = await store.DiscardParkedAsync(jobIds[0], CancellationToken.None);

        Assert.False(discarded);
        var row = Assert.Single(await ReadRowsAsync(kind, CancellationToken.None));
        Assert.Equal(PendingState, row.State);
    }

    #endregion

    #region Drainer Tests

    [Fact]
    public async Task Drainer_WhenTheLastAttemptFails_ParksTheJob()
    {
        var kind = CreateKind();
        await using var serviceProvider = CreateServiceProvider(kind, new HandlerProbe(), false);
        var dispatcher = serviceProvider.GetRequiredService<IJobDispatcher>();
        var options = new DispatchOptions
        {
            MaxAttempts = 2,
            InitialBackoff = TimeSpan.FromMilliseconds(10),
            MaxBackoff = TimeSpan.FromMilliseconds(20),
        };
        await dispatcher.DispatchAsync(new E2eJob("parks"), options, CancellationToken.None);
        var drainer = serviceProvider.GetServices<IHostedService>().Single(IsDrainer);

        await drainer.StartAsync(CancellationToken.None);
        JobRow parked;
        try
        {
            parked = await WaitForStateAsync(kind, ParkedState, CancellationToken.None);
        }
        finally
        {
            await drainer.StopAsync(CancellationToken.None);
        }

        Assert.Equal(2, parked.Attempts);
        Assert.Equal("System.InvalidOperationException", parked.LastFailureType);
        Assert.NotNull(parked.ProtectedPayload);
    }

    [Fact]
    public async Task Drainer_WhenThePayloadDoesNotUnprotect_ParksTheJob()
    {
        var kind = CreateKind();
        var probe = new HandlerProbe();
        await using var serviceProvider = CreateServiceProvider(kind, probe, true);
        var dispatcher = serviceProvider.GetRequiredService<IJobDispatcher>();
        await dispatcher.DispatchAsync(new E2eJob("unreadable"), null, CancellationToken.None);
        var drainer = serviceProvider.GetServices<IHostedService>().Single(IsDrainer);

        await drainer.StartAsync(CancellationToken.None);
        JobRow parked;
        try
        {
            parked = await WaitForStateAsync(kind, ParkedState, CancellationToken.None);
        }
        finally
        {
            await drainer.StopAsync(CancellationToken.None);
        }

        Assert.Equal(1, parked.Attempts);
        Assert.Equal("System.Security.Cryptography.CryptographicException", parked.LastFailureType);
        Assert.Equal(0, probe.Runs);
    }

    #endregion

    #region HasPendingAsync Tests

    [Fact]
    public async Task HasPendingAsync_ReportsOnlyTheTenantThatOwnsAPendingJob()
    {
        var kind = CreateKind();
        await using var serviceProvider = CreateServiceProvider(kind, new HandlerProbe(), false);
        var storeManagerFactory = serviceProvider.GetRequiredService<IStoreManagerFactory>();
        var tenantId = CreateTenantId();
        await AddOwnedJobAsync(storeManagerFactory, kind, tenantId, "e30=", CancellationToken.None);
        await using var storeManager = await storeManagerFactory.CreateAsync(
            CancellationToken.None
        );
        var store = storeManager.GetStore<IDispatchJobStore>();

        var ownerHasPending = await store.HasPendingAsync(tenantId, CancellationToken.None);
        var otherHasPending = await store.HasPendingAsync(CreateTenantId(), CancellationToken.None);

        Assert.True(ownerHasPending);
        Assert.False(otherHasPending);
    }

    #endregion

    #region GetProtectedPayloadPageAsync Tests

    [Fact]
    public async Task GetProtectedPayloadPageAsync_ForATenant_PagesItsPayloadsThatStartWithAPrefix()
    {
        var kind = CreateKind();
        await using var serviceProvider = CreateServiceProvider(kind, new HandlerProbe(), false);
        var storeManagerFactory = serviceProvider.GetRequiredService<IStoreManagerFactory>();
        var prefix = $"k:{Guid.CreateVersion7():D}";
        var tenantId = CreateTenantId();
        var firstId = await AddOwnedJobAsync(
            storeManagerFactory,
            kind,
            tenantId,
            $"{prefix}|first",
            CancellationToken.None
        );
        var secondId = await AddOwnedJobAsync(
            storeManagerFactory,
            kind,
            tenantId,
            $"{prefix}|second",
            CancellationToken.None
        );
        await AddOwnedJobAsync(
            storeManagerFactory,
            kind,
            CreateTenantId(),
            $"{prefix}|other-tenant",
            CancellationToken.None
        );
        await AddOwnedJobAsync(
            storeManagerFactory,
            kind,
            null,
            $"{prefix}|platform",
            CancellationToken.None
        );
        await using var storeManager = await storeManagerFactory.CreateAsync(
            CancellationToken.None
        );
        var store = storeManager.GetStore<IDispatchJobStore>();
        string[] prefixes = [prefix];

        var firstPage = await store.GetProtectedPayloadPageAsync(
            tenantId,
            prefixes,
            new PageRequest { Limit = 1 },
            CancellationToken.None
        );
        var secondPage = await store.GetProtectedPayloadPageAsync(
            tenantId,
            prefixes,
            new PageRequest { Cursor = firstPage.NextCursor, Limit = 1 },
            CancellationToken.None
        );

        var firstItem = Assert.Single(firstPage.Items);
        Assert.Equal(firstId, firstItem.JobId);
        Assert.NotNull(firstPage.NextCursor);
        var secondItem = Assert.Single(secondPage.Items);
        Assert.Equal(secondId, secondItem.JobId);
        Assert.Equal($"{prefix}|second", secondItem.ProtectedPayload);
        Assert.Null(secondPage.NextCursor);
    }

    [Fact]
    public async Task GetProtectedPayloadPageAsync_ForThePlatform_ReadsOnlyThePayloadsOfNoTenant()
    {
        var kind = CreateKind();
        await using var serviceProvider = CreateServiceProvider(kind, new HandlerProbe(), false);
        var storeManagerFactory = serviceProvider.GetRequiredService<IStoreManagerFactory>();
        var prefix = $"k:{Guid.CreateVersion7():D}";
        await AddOwnedJobAsync(
            storeManagerFactory,
            kind,
            CreateTenantId(),
            $"{prefix}|tenant",
            CancellationToken.None
        );
        var platformId = await AddOwnedJobAsync(
            storeManagerFactory,
            kind,
            null,
            $"{prefix}|platform",
            CancellationToken.None
        );
        await using var storeManager = await storeManagerFactory.CreateAsync(
            CancellationToken.None
        );
        var store = storeManager.GetStore<IDispatchJobStore>();
        string[] prefixes = [prefix];

        var page = await store.GetProtectedPayloadPageAsync(
            null,
            prefixes,
            new PageRequest { Limit = 10 },
            CancellationToken.None
        );

        var item = Assert.Single(page.Items);
        Assert.Equal(platformId, item.JobId);
        Assert.Equal($"{prefix}|platform", item.ProtectedPayload);
        Assert.Null(page.NextCursor);
    }

    [Fact]
    public async Task GetProtectedPayloadPageAsync_WithoutAPrefix_ThrowsArgumentException()
    {
        var exception = await GetProtectedPayloadPageFailureAsync([], CancellationToken.None);

        Assert.Equal("payloadPrefixes", exception.ParamName);
        Assert.Equal(
            "At least one non-empty prefix is required. (Parameter 'payloadPrefixes')",
            exception.Message
        );
    }

    [Fact]
    public async Task GetProtectedPayloadPageAsync_WithAnEmptyFirstPrefix_ThrowsArgumentException()
    {
        var exception = await GetProtectedPayloadPageFailureAsync(
            ["", "k:"],
            CancellationToken.None
        );

        Assert.Equal("payloadPrefixes", exception.ParamName);
        Assert.Equal(
            "At least one non-empty prefix is required. (Parameter 'payloadPrefixes')",
            exception.Message
        );
    }

    [Fact]
    public async Task GetProtectedPayloadPageAsync_WithPrefixesOfDifferentLengths_ThrowsArgumentException()
    {
        var exception = await GetProtectedPayloadPageFailureAsync(
            ["k:a", "k:bc"],
            CancellationToken.None
        );

        Assert.Equal("payloadPrefixes", exception.ParamName);
        Assert.Equal(
            "The prefixes must all have the same length. (Parameter 'payloadPrefixes')",
            exception.Message
        );
    }

    #endregion

    #region UpdateProtectedPayloadAsync Tests

    [Fact]
    public async Task UpdateProtectedPayloadAsync_WhenTheRowHoldsThePayloadRead_ReplacesIt()
    {
        var kind = CreateKind();
        await using var serviceProvider = CreateServiceProvider(kind, new HandlerProbe(), false);
        var storeManagerFactory = serviceProvider.GetRequiredService<IStoreManagerFactory>();
        var jobId = await AddOwnedJobAsync(
            storeManagerFactory,
            kind,
            null,
            "read-payload",
            CancellationToken.None
        );
        await using var storeManager = await storeManagerFactory.CreateAsync(
            CancellationToken.None
        );
        var store = storeManager.GetStore<IDispatchJobStore>();

        var updated = await store.UpdateProtectedPayloadAsync(
            jobId,
            "read-payload",
            "rewrapped-payload",
            CancellationToken.None
        );

        Assert.True(updated);
        var row = Assert.Single(await ReadRowsAsync(kind, CancellationToken.None));
        Assert.Equal("rewrapped-payload", row.ProtectedPayload);
    }

    [Fact]
    public async Task UpdateProtectedPayloadAsync_WhenTheRowHoldsAnotherPayload_ChangesNothing()
    {
        var kind = CreateKind();
        await using var serviceProvider = CreateServiceProvider(kind, new HandlerProbe(), false);
        var storeManagerFactory = serviceProvider.GetRequiredService<IStoreManagerFactory>();
        var jobId = await AddOwnedJobAsync(
            storeManagerFactory,
            kind,
            null,
            "current-payload",
            CancellationToken.None
        );
        await using var storeManager = await storeManagerFactory.CreateAsync(
            CancellationToken.None
        );
        var store = storeManager.GetStore<IDispatchJobStore>();

        var updated = await store.UpdateProtectedPayloadAsync(
            jobId,
            "read-payload",
            "rewrapped-payload",
            CancellationToken.None
        );

        Assert.False(updated);
        var row = Assert.Single(await ReadRowsAsync(kind, CancellationToken.None));
        Assert.Equal("current-payload", row.ProtectedPayload);
    }

    #endregion

    private static string CreateTenantId() => $"e2e-{Guid.CreateVersion7():N}";

    private static async ValueTask<Guid> AddOwnedJobAsync(
        IStoreManagerFactory storeManagerFactory,
        string kind,
        string? tenantId,
        string protectedPayload,
        CancellationToken cancellationToken
    )
    {
        var jobId = Guid.CreateVersion7();
        await using var storeManager = await storeManagerFactory.CreateAsync(cancellationToken);
        var store = storeManager.GetStore<IDispatchJobStore>();
        await store.AddAsync(
            CreateRecord(kind, jobId) with
            {
                TenantId = tenantId,
                ProtectedPayload = protectedPayload,
            },
            cancellationToken
        );
        await storeManager.SaveChangesAsync(cancellationToken);
        return jobId;
    }

    // The page read refuses its prefixes before it reaches the database, so the store throws on the first call.
    private async ValueTask<ArgumentException> GetProtectedPayloadPageFailureAsync(
        string[] prefixes,
        CancellationToken cancellationToken
    )
    {
        await using var serviceProvider = CreateServiceProvider(
            CreateKind(),
            new HandlerProbe(),
            false
        );
        var storeManagerFactory = serviceProvider.GetRequiredService<IStoreManagerFactory>();
        await using var storeManager = await storeManagerFactory.CreateAsync(cancellationToken);
        var store = storeManager.GetStore<IDispatchJobStore>();
        var page = new PageRequest { Limit = 10 };

        return await Assert.ThrowsAsync<ArgumentException>(async () =>
            await store.GetProtectedPayloadPageAsync(null, prefixes, page, cancellationToken)
        );
    }

    // The drainer is the hosted service of a type the test assembly can't name.
    private static bool IsDrainer(IHostedService service) =>
        service.GetType().Name == "OutboxJobDrainer";

    // Adds one job of the kind, claims it and parks it, and returns its identifier.
    private static async ValueTask<Guid> ParkOneJobAsync(
        IStoreManagerFactory storeManagerFactory,
        IDispatchJobStore store,
        string kind,
        CancellationToken cancellationToken
    )
    {
        var jobIds = await AddJobsAsync(storeManagerFactory, kind, 1, cancellationToken);
        var token = Guid.NewGuid();
        await store.ClaimAsync(CreateClaim(kind, "owner", token, 10), cancellationToken);
        var failure = new DispatchJobFailure { ExceptionType = "System.Exception", EventId = 1 };
        await store.ParkAsync(jobIds[0], token, failure, cancellationToken);
        return jobIds[0];
    }

    // Lists the parked jobs among the given identifiers by reading every parked page of the cell, whatever other tests
    // parked.
    private static async ValueTask<List<ParkedDispatchJob>> ListParkedAsync(
        IDispatchJobStore store,
        Guid[] jobIds,
        int limit,
        CancellationToken cancellationToken
    )
    {
        var listed = new List<ParkedDispatchJob>();
        string? cursor = null;
        do
        {
            var request = new PageRequest { Cursor = cursor, Limit = limit };
            var page = await store.GetParkedPageAsync(request, cancellationToken);
            listed.AddRange(page.Items.Where(job => jobIds.Contains(job.Id)));
            cursor = page.NextCursor;
        } while (cursor is not null);

        return listed;
    }

    private static string CreateKind() => $"e2e-{Guid.NewGuid():N}";

    private static DispatchJobClaim CreateClaim(string kind, string owner, Guid token, int limit) =>
        new()
        {
            Owner = owner,
            Token = token,
            Duration = ClaimDuration,
            Kinds = [kind],
            Limit = limit,
        };

    private ServiceProvider CreateServiceProvider(
        string kind,
        HandlerProbe probe,
        bool failToUnprotect,
        IDispatchCoordinator? coordinator = null
    )
    {
        var serviceCollection = new ServiceCollection();
        if (coordinator is not null)
            serviceCollection.AddSingleton(coordinator);
        serviceCollection.AddLogging();
        serviceCollection.AddSingleton<IDataProtectionProvider>(
            new EphemeralDataProtectionProvider()
        );
        serviceCollection.AddSingleton<IAmbientTenantAccessor, TestAmbientTenantAccessor>();
        serviceCollection.AddDbContextFactory<OpenIdDbContext>(
            (serviceProvider, dbOptions) =>
            {
                var accessor = serviceProvider.GetRequiredService<IAmbientTenantAccessor>();
                dbOptions.UseOpenIdNpgsql(fixture.RuntimeConnectionString, accessor);
            }
        );
        serviceCollection
            .AddEntityFrameworkCorePersistence<OpenIdDbContext>()
            .AddDispatchEntityFramework();
        serviceCollection.AddSingleton<IDispatchPayloadProtector>(
            new FakePayloadProtector(failToUnprotect)
        );
        serviceCollection.AddSingleton<IDispatchJobOwnerContext>(new FakeOwnerContext());
        serviceCollection.AddSingleton(probe);
        serviceCollection
            .AddDispatchServices()
            .AddOutboxJobDispatcher(options =>
            {
                options.PollInterval = TimeSpan.FromMilliseconds(100);
                options.ClaimDuration = TimeSpan.FromSeconds(30);
            });
        serviceCollection.AddDispatchJobHandler<E2eJob, FailingHandler>(
            kind,
            options => options.Timeout = TimeSpan.FromSeconds(5)
        );
        return serviceCollection.BuildServiceProvider();
    }

    private static DispatchJobRecord CreateRecord(string kind, Guid jobId)
    {
        var now = DateTimeOffset.UtcNow;
        return new DispatchJobRecord
        {
            Id = jobId,
            Kind = kind,
            ProtectedPayload = "e30=",
            Options = DispatchOptions.Default,
            DueWhen = now.AddMinutes(-1),
            CreatedWhen = now,
        };
    }

    private static async ValueTask<Guid[]> AddJobsAsync(
        IStoreManagerFactory storeManagerFactory,
        string kind,
        int count,
        CancellationToken cancellationToken
    )
    {
        var jobIds = new List<Guid>();
        await using var storeManager = await storeManagerFactory.CreateAsync(cancellationToken);
        var store = storeManager.GetStore<IDispatchJobStore>();
        for (var index = 0; index < count; index++)
        {
            var jobId = Guid.CreateVersion7();
            jobIds.Add(jobId);
            var job = CreateRecord(kind, jobId);
            await store.AddAsync(job, cancellationToken);
        }

        await storeManager.SaveChangesAsync(cancellationToken);
        return jobIds.ToArray();
    }

    private async ValueTask ExecuteOwnerSqlAsync(
        string sql,
        (string Name, Guid Value)[] parameters,
        CancellationToken cancellationToken
    )
    {
        await using var connection = new NpgsqlConnection(fixture.OwnerConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    // Ends every claim on the kind's rows on the database's clock, as the claim's duration passing would.
    private async ValueTask ExpireClaimsAsync(string kind, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(fixture.OwnerConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            UPDATE "DispatchJobs"
            SET "ClaimExpiresWhen" = now()
            WHERE "Kind" = @kind AND "ClaimExpiresWhen" IS NOT NULL
            """,
            connection
        );
        command.Parameters.AddWithValue("kind", kind);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async ValueTask<List<JobRow>> ReadRowsAsync(
        string kind,
        CancellationToken cancellationToken
    )
    {
        await using var connection = new NpgsqlConnection(fixture.OwnerConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand(
            """
            SELECT "State", "Attempts", "LastFailureType", "ProtectedPayload"
            FROM "DispatchJobs"
            WHERE "Kind" = @kind
            """,
            connection
        );
        command.Parameters.AddWithValue("kind", kind);

        var rows = new List<JobRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var lastFailureType = reader.IsDBNull(2) ? null : reader.GetString(2);
            var protectedPayload = reader.IsDBNull(3) ? null : reader.GetString(3);
            rows.Add(
                new JobRow(
                    reader.GetString(0),
                    reader.GetInt32(1),
                    lastFailureType,
                    protectedPayload
                )
            );
        }

        return rows;
    }

    private async ValueTask<JobRow> WaitForStateAsync(
        string kind,
        string state,
        CancellationToken cancellationToken
    )
    {
        var deadline = DateTimeOffset.UtcNow + WaitLimit;
        while (DateTimeOffset.UtcNow < deadline)
        {
            var rows = await ReadRowsAsync(kind, cancellationToken);
            var match = rows.FirstOrDefault(x => x.State == state);
            if (match is not null)
                return match;

            await Task.Delay(PollDelay, cancellationToken);
        }

        throw new TimeoutException($"No '{kind}' job reached the '{state}' state in {WaitLimit}.");
    }

    private sealed record JobRow(
        string State,
        int Attempts,
        string? LastFailureType,
        string? ProtectedPayload
    );

    private sealed record E2eJob(string Name) : IDispatchJob;

    private sealed class WakeCounter : IDispatchCoordinator
    {
        private int _wakes;

        public int Wakes => Volatile.Read(ref _wakes);

        public ValueTask<string> GetClaimOwnerAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult("wake-counter");

        public ValueTask PublishWakeAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _wakes);
            return ValueTask.CompletedTask;
        }

        public IAsyncEnumerable<DispatchWake> WatchWakesAsync(
            CancellationToken cancellationToken
        ) => throw new NotSupportedException();

        public IAsyncEnumerable<string> WatchDeparturesAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<IAsyncDisposable?> TryAcquirePermitAsync(
            DispatchPermitRequest request,
            CancellationToken cancellationToken
        ) => throw new NotSupportedException();

        public ValueTask<bool> TryClaimPassAsync(
            string pass,
            TimeSpan interval,
            DateTimeOffset now,
            CancellationToken cancellationToken
        ) => throw new NotSupportedException();
    }

    private sealed class HandlerProbe
    {
        private int _runs;

        public int Runs => Volatile.Read(ref _runs);

        public void Record() => Interlocked.Increment(ref _runs);
    }

    private sealed class FailingHandler(HandlerProbe probe) : IDispatchJobHandler<E2eJob>
    {
        public async ValueTask HandleAsync(
            E2eJob job,
            DispatchContext context,
            CancellationToken cancellationToken
        )
        {
            probe.Record();
            await Task.Yield();
            throw new InvalidOperationException("The end-to-end handler always fails.");
        }
    }

    private sealed class FakePayloadProtector(bool failToUnprotect) : IDispatchPayloadProtector
    {
        public ValueTask<string> ProtectAsync(
            string? tenantId,
            Guid jobId,
            JsonElement payload,
            CancellationToken cancellationToken
        )
        {
            return ValueTask.FromResult(payload.GetRawText());
        }

        public ValueTask<JsonElement> UnprotectAsync(
            string? tenantId,
            Guid jobId,
            string protectedPayload,
            CancellationToken cancellationToken
        )
        {
            if (failToUnprotect)
                throw new CryptographicException("The end-to-end payload does not unprotect.");

            var element = JsonSerializer.Deserialize<JsonElement>(protectedPayload);
            return ValueTask.FromResult(element);
        }
    }

    private sealed class FakeOwnerContext : IDispatchJobOwnerContext
    {
        public string? CurrentTenantId => null;

        public IDisposable BeginScope(string? tenantId) => new NoopScope();

        private sealed class NoopScope : IDisposable
        {
            public void Dispose() { }
        }
    }

    private sealed class TestAmbientTenantAccessor : IAmbientTenantAccessor
    {
        public bool IsScoped => false;

        public string? TenantId => null;

        public bool IsUnscoped => true;

        public string? UnscopedReason => "end-to-end dispatch test";

        public IDisposable BeginScope(string tenantId) => new NoopScope();

        public IDisposable BeginUnscoped(string reason) => new NoopScope();

        private sealed class NoopScope : IDisposable
        {
            public void Dispose() { }
        }
    }
}
