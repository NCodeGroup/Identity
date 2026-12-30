// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using NCode.Identity.OpenId.Persistence.EntityFramework.Logging;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Stores;

public sealed class EntityStoreManagerTests
{
    private sealed class ScriptedDbContext : DbContext
    {
        public Queue<Exception?> Outcomes { get; } = new();

        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
            Outcomes.Dequeue() is { } exception
                ? Task.FromException<int>(exception)
                : Task.FromResult(0);
    }

    private sealed class ScriptedDbContextFactory(ScriptedDbContext dbContext)
        : IDbContextFactory<ScriptedDbContext>
    {
        public ScriptedDbContext CreateDbContext() => dbContext;
    }

    private FakeLogger<EntityStoreManager<ScriptedDbContext>> Logger { get; } = new();

    private EntityStoreManager<ScriptedDbContext> CreateStoreManager(params Exception?[] outcomes)
    {
        var dbContext = new ScriptedDbContext();
        foreach (var outcome in outcomes)
        {
            dbContext.Outcomes.Enqueue(outcome);
        }

        return new EntityStoreManager<ScriptedDbContext>(
            Mock.Of<IServiceProvider>(),
            new ScriptedDbContextFactory(dbContext),
            Logger
        );
    }

    #region SaveChangesAsync Tests

    [Fact]
    public async Task SaveChangesAsync_WhenAConcurrencyCheckFails_ThrowsStoreConcurrencyException()
    {
        var concurrencyException = new DbUpdateConcurrencyException("conflict");
        await using var storeManager = CreateStoreManager(concurrencyException);

        var exception = await Assert.ThrowsAsync<StoreConcurrencyException>(async () =>
            await storeManager.SaveChangesAsync(CancellationToken.None)
        );

        Assert.Same(concurrencyException, exception.InnerException);
    }

    [Fact]
    public async Task SaveChangesAsync_WhenTheSaveFailsOtherwise_RethrowsTheException()
    {
        var updateException = new DbUpdateException("failure");
        await using var storeManager = CreateStoreManager(updateException);

        var exception = await Assert.ThrowsAsync<DbUpdateException>(async () =>
            await storeManager.SaveChangesAsync(CancellationToken.None)
        );

        Assert.Same(updateException, exception);
    }

    #endregion

    #region OnSaved Tests

    [Fact]
    public async Task OnSaved_WhenTheSaveCommits_RunsEachCallbackOnceInOrder()
    {
        await using var storeManager = CreateStoreManager(null, null);
        List<int> calls = [];
        storeManager.OnSaved(() => calls.Add(1));
        storeManager.OnSaved(() => calls.Add(2));

        Assert.Empty(calls);

        await storeManager.SaveChangesAsync(CancellationToken.None);
        await storeManager.SaveChangesAsync(CancellationToken.None);

        Assert.Equal([1, 2], calls);
    }

    [Fact]
    public async Task OnSaved_WhenTheSaveThrows_RunsTheCallbackOnlyAfterTheNextSaveCommits()
    {
        await using var storeManager = CreateStoreManager(new DbUpdateException("failure"), null);
        var calls = 0;
        storeManager.OnSaved(() => calls++);

        await Assert.ThrowsAsync<DbUpdateException>(async () =>
            await storeManager.SaveChangesAsync(CancellationToken.None)
        );
        Assert.Equal(0, calls);

        await storeManager.SaveChangesAsync(CancellationToken.None);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task OnSaved_WhenACallbackThrows_LogsItAndRunsTheLaterCallbacks()
    {
        await using var storeManager = CreateStoreManager((Exception?)null);
        var failure = new InvalidOperationException("failure");
        List<int> calls = [];
        storeManager.OnSaved(() => throw failure);
        storeManager.OnSaved(() => calls.Add(2));

        await storeManager.SaveChangesAsync(CancellationToken.None);

        Assert.Equal([2], calls);
        var record = Assert.Single(Logger.Collector.GetSnapshot());
        Assert.Equal(LogLevel.Error, record.Level);
        Assert.Equal(EventIds.SavedCallbackFailed, record.Id.Id);
        Assert.Same(failure, record.Exception);
    }

    [Fact]
    public async Task OnSaved_WhenTheCallbackIsNull_Throws()
    {
        await using var storeManager = CreateStoreManager();

        Assert.Throws<ArgumentNullException>(() => storeManager.OnSaved(null!));
    }

    #endregion
}
