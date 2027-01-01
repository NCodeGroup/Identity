// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.OpenId.Accounts.Credentials;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Accounts.Stores;
using NCode.Identity.Persistence;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Secrets.Persistence.Protection;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Accounts.Stores;

// An account's credentials belong to it through a Restrict foreign key, so the store removes them with the account in
// the same unit of work (ADR-1212). SQLite enforces the foreign key, which a credential row left behind would violate,
// and the concurrency token that a credential's update or removal stages from the caller's read.
public sealed class LocalAccountCredentialRemovalTests : IAsyncLifetime
{
    private const string TenantId = "tenant-1";

    private SqliteConnection Connection { get; }
    private ServiceProvider Provider { get; }
    private OpenIdDbContext DbContext { get; }
    private IDisposable TenantScope { get; }
    private LocalAccountStore Store { get; }

    private ILocalAccountCredentialStore Credentials => Store;

    public LocalAccountCredentialRemovalTests()
    {
        Connection = new SqliteConnection("DataSource=:memory:");
        Connection.Open();

        var serviceCollection = new ServiceCollection();
        serviceCollection.AddTestOpenIdDbContext(options => options.UseSqlite(Connection));

        Provider = serviceCollection.BuildServiceProvider();
        DbContext = Provider.GetRequiredService<OpenIdDbContext>();
        DbContext.Database.EnsureCreated();
        var keyGenerator = Provider.GetRequiredService<ISurrogateKeyGenerator>();
        DbContext.SeedTenant(keyGenerator, TenantId);
        TenantScope = Provider.GetRequiredService<TestAmbientTenantAccessor>().BeginScope(TenantId);

        // Every credential these tests add holds no secret, so the store never asks for a protector.
        Store = new LocalAccountStore(
            new Mock<IStoreProvider>(MockBehavior.Strict).Object,
            keyGenerator,
            TestPageCursorProtector.Instance,
            new Mock<IPasswordHasher>(MockBehavior.Strict).Object,
            new Mock<ISecretProtectorProvider>(MockBehavior.Strict).Object,
            DbContext
        );
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        TenantScope.Dispose();
        await DbContext.DisposeAsync();
        await Provider.DisposeAsync();
        await Connection.DisposeAsync();
    }

    #region Helpers

    private async ValueTask AddAccountWithCredentialsAsync(
        string localAccountId,
        string userName,
        CancellationToken cancellationToken = default
    )
    {
        var account = new PersistedLocalAccount
        {
            TenantId = TenantId,
            ConnectionId = TestOpenIdDbContextSetup.LocalConnectionId(TenantId),
            LocalAccountId = localAccountId,
            UserName = userName,
            DisplayName = userName,
            Email = null,
            EmailVerified = false,
            SecurityStamp = "stamp",
            IsEnabled = true,
            Claims = [new PersistedLocalAccountClaim { Type = "role", Value = "admin" }],
            ConcurrencyToken = string.Empty,
        };
        await Store.AddAsync(account, password: null, cancellationToken);
        await SaveAndDetachAsync(cancellationToken);

        foreach (var kind in new[] { "totp", "recovery_code" })
        {
            var credential = new PersistedLocalAccountCredential
            {
                TenantId = TenantId,
                LocalAccountId = localAccountId,
                CredentialId = string.Empty,
                Kind = kind,
                Name = $"{userName}-{kind}",
                CreatedWhen = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
                Data = JsonElement.Parse("{}"),
                ConcurrencyToken = string.Empty,
            };
            var added = await Credentials.AddAsync(credential, default, cancellationToken);
            Assert.True(added);
        }

        await SaveAndDetachAsync(cancellationToken);
    }

    private async ValueTask SaveAndDetachAsync(CancellationToken cancellationToken = default)
    {
        await DbContext.SaveChangesAsync(cancellationToken);
        DbContext.ChangeTracker.Clear();
    }

    private async ValueTask<List<string>> ListCredentialNamesAsync(
        CancellationToken cancellationToken = default
    ) =>
        await DbContext
            .Set<LocalAccountCredentialEntity>()
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Select(entity => entity.Name)
            .OrderBy(name => name)
            .ToListAsync(cancellationToken);

    // Reads a credential as the store's callers hold it. GetByAccountAsync orders by CreatedWhen, a DateTimeOffset
    // that SQLite can't order, so the tests read the row straight from the context.
    private async ValueTask<PersistedLocalAccountCredential> ReadCredentialAsync(
        string name,
        CancellationToken cancellationToken = default
    ) =>
        await DbContext
            .Set<LocalAccountCredentialEntity>()
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(entity => entity.Name == name)
            .Select(entity => new PersistedLocalAccountCredential
            {
                TenantId = TenantId,
                LocalAccountId = entity.Account.LocalAccountId,
                CredentialId = entity.CredentialId,
                Kind = entity.Kind,
                Name = entity.Name,
                ExternalId = entity.ExternalId,
                CreatedWhen = entity.CreatedWhen,
                LastUsedWhen = entity.LastUsedWhen,
                FailureCount = entity.FailureCount,
                Data = entity.DataJson,
                HasSecret = entity.ProtectedSecret != null,
                ConcurrencyToken = entity.ConcurrencyToken,
            })
            .SingleAsync(cancellationToken);

    #endregion

    #region UpdateAsync Tests

    [Fact]
    public async Task UpdateAsync_CredentialChangedSinceTheRead_FailsTheSave()
    {
        await AddAccountWithCredentialsAsync("account-1", "alice");
        var staleRead = await ReadCredentialAsync("alice-totp");
        var freshRead = await ReadCredentialAsync("alice-totp");
        freshRead.FailureCount = 1;
        await Credentials.UpdateAsync(freshRead, CancellationToken.None);
        await SaveAndDetachAsync();

        staleRead.FailureCount = 2;
        await Credentials.UpdateAsync(staleRead, CancellationToken.None);

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(async () =>
            await DbContext.SaveChangesAsync()
        );
    }

    #endregion

    #region RemoveAsync Tests

    [Fact]
    public async Task RemoveAsync_AccountWithCredentials_RemovesItsCredentials()
    {
        await AddAccountWithCredentialsAsync("account-1", "alice");
        await AddAccountWithCredentialsAsync("account-2", "bob");

        await Store.RemoveAsync("account-1", CancellationToken.None);
        await SaveAndDetachAsync();

        var names = await ListCredentialNamesAsync();
        Assert.Equal(["bob-recovery_code", "bob-totp"], names);
    }

    [Fact]
    public async Task RemoveAsync_CredentialChangedSinceTheRead_FailsTheSave()
    {
        await AddAccountWithCredentialsAsync("account-1", "alice");
        var staleRead = await ReadCredentialAsync("alice-totp");
        var freshRead = await ReadCredentialAsync("alice-totp");
        freshRead.FailureCount = 1;
        await Credentials.UpdateAsync(freshRead, CancellationToken.None);
        await SaveAndDetachAsync();

        await Credentials.RemoveAsync(staleRead, CancellationToken.None);

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(async () =>
            await DbContext.SaveChangesAsync()
        );
    }

    #endregion

    #region RemoveAllAsync Tests

    [Fact]
    public async Task RemoveAllAsync_ConnectionWithCredentials_RemovesEveryAccountsCredentials()
    {
        await AddAccountWithCredentialsAsync("account-1", "alice");
        await AddAccountWithCredentialsAsync("account-2", "bob");

        await Store.RemoveAllAsync(
            TestOpenIdDbContextSetup.LocalConnectionId(TenantId),
            CancellationToken.None
        );
        await SaveAndDetachAsync();

        var names = await ListCredentialNamesAsync();
        Assert.Empty(names);
    }

    #endregion
}
