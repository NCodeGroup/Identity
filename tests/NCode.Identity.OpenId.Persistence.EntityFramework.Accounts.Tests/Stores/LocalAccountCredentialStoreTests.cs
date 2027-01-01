// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NCode.Buffers;
using NCode.Identity.OpenId.Accounts.Credentials;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Accounts.Stores;
using NCode.Identity.Persistence;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Secrets.Persistence.Protection;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Accounts.Stores;

public sealed class LocalAccountCredentialStoreTests : IAsyncLifetime
{
    private const string TenantA = "tenant-a";
    private const string TenantB = "tenant-b";
    private const string AccountA = "account-a";
    private const string AccountB = "account-b";
    private const string ConnectionA = "tenant-a-local";
    private const string ConnectionB = "tenant-b-local";
    private const string Totp = "totp";
    private const string RecoveryCode = "recovery_code";
    private const string SecretText = "JBSWY3DPEHPK3PXP";

    private static byte[] Password { get; } = "correct horse battery staple"u8.ToArray();

    private static byte[] Secret { get; } = "JBSWY3DPEHPK3PXP"u8.ToArray();

    private static DateTimeOffset CreatedWhen { get; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private MockRepository MockRepository { get; } = new(MockBehavior.Strict);
    private Mock<ISecretProtectorProvider> ProtectorProvider { get; }
    private ServiceProvider Provider { get; }
    private OpenIdDbContext DbContext { get; }
    private TestAmbientTenantAccessor Accessor { get; }
    private LocalAccountStore Store { get; }

    private ILocalAccountCredentialStore Credentials => Store;

    public LocalAccountCredentialStoreTests()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddTestOpenIdDbContext(options =>
            options.UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
        );

        Provider = serviceCollection.BuildServiceProvider();
        DbContext = Provider.GetRequiredService<OpenIdDbContext>();
        Accessor = Provider.GetRequiredService<TestAmbientTenantAccessor>();
        var keyGenerator = Provider.GetRequiredService<ISurrogateKeyGenerator>();
        DbContext.SeedTenant(keyGenerator, TenantA);
        DbContext.SeedTenant(keyGenerator, TenantB);

        ProtectorProvider = MockRepository.Create<ISecretProtectorProvider>();
        Store = CreateStore(keyGenerator, DbContext);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        MockRepository.Verify();
        await DbContext.DisposeAsync();
        await Provider.DisposeAsync();
    }

    #region Helpers

    private void SetupProtector()
    {
        var protector = new TestSecretProtector(SecretOwner.Platform);
        ProtectorProvider
            .Setup(x =>
                x.GetProtectorAsync(
                    It.IsAny<SecretOwner>(),
                    It.IsAny<IReadOnlyCollection<string>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(protector)
            .Verifiable();
    }

    private LocalAccountStore CreateStore(
        ISurrogateKeyGenerator keyGenerator,
        OpenIdDbContext dbContext
    )
    {
        return new LocalAccountStore(
            MockRepository.Create<IStoreProvider>().Object,
            keyGenerator,
            TestPageCursorProtector.Instance,
            new PlainPasswordHasher(),
            ProtectorProvider.Object,
            dbContext
        );
    }

    private static PersistedLocalAccount CreateAccount(
        string tenantId,
        string accountId,
        string userName
    ) =>
        new()
        {
            TenantId = tenantId,
            ConnectionId = TestOpenIdDbContextSetup.LocalConnectionId(tenantId),
            LocalAccountId = accountId,
            UserName = userName,
            DisplayName = userName,
            Email = $"{userName}@example.com",
            EmailVerified = true,
            IsEnabled = true,
            Claims = [],
            ConcurrencyToken = string.Empty,
        };

    private async ValueTask AddAccountAsync(
        string tenantId,
        string accountId,
        string userName,
        CancellationToken cancellationToken = default
    )
    {
        var account = CreateAccount(tenantId, accountId, userName);
        await Store.AddAsync(account, Password, cancellationToken);
        await SaveAndDetachAsync(cancellationToken);
    }

    private async ValueTask SaveAndDetachAsync(CancellationToken cancellationToken = default)
    {
        await DbContext.SaveChangesAsync(cancellationToken);
        DbContext.ChangeTracker.Clear();
    }

    private static PersistedLocalAccountCredential CreateCredential(
        string accountId,
        string kind,
        string name,
        string? externalId = null
    )
    {
        var data = JsonElement.Parse("{}");
        return new PersistedLocalAccountCredential
        {
            TenantId = string.Empty,
            LocalAccountId = accountId,
            CredentialId = string.Empty,
            Kind = kind,
            Name = name,
            ExternalId = externalId,
            CreatedWhen = CreatedWhen,
            Data = data,
            ConcurrencyToken = string.Empty,
        };
    }

    private async ValueTask<bool> AddCredentialAsync(
        PersistedLocalAccountCredential credential,
        ReadOnlyMemory<byte> secret,
        CancellationToken cancellationToken = default
    )
    {
        var added = await Credentials.AddAsync(credential, secret, cancellationToken);
        await SaveAndDetachAsync(cancellationToken);
        return added;
    }

    private async ValueTask<IReadOnlyList<PersistedLocalAccountCredential>> ListAsync(
        string tenantId,
        string accountId,
        CancellationToken cancellationToken = default
    )
    {
        Accessor.TenantId = tenantId;
        return await Credentials.GetByAccountAsync(accountId, cancellationToken);
    }

    private sealed class PlainPasswordHasher : IPasswordHasher
    {
        public string DummyPasswordHash => "plain:dummy";

        public string HashPassword(ReadOnlySpan<byte> password) =>
            "plain:" + BinaryTextEncoding.EncodeToString(password, BinaryTextFormat.Base64);

        public PasswordVerificationResult VerifyHashedPassword(
            string hashedPassword,
            ReadOnlySpan<byte> password
        ) =>
            string.Equals(hashedPassword, HashPassword(password), StringComparison.Ordinal)
                ? PasswordVerificationResult.Success
                : PasswordVerificationResult.Failed;
    }

    #endregion

    #region GetByAccountAsync Tests

    [Fact]
    public async Task GetByAccountAsync_CredentialWithASecret_ReportsHasSecretWithoutTheEnvelope()
    {
        SetupProtector();
        await AddAccountAsync(TenantA, AccountA, "alice");
        Accessor.TenantId = TenantA;
        await AddCredentialAsync(CreateCredential(AccountA, Totp, "phone"), Secret);

        var listed = await ListAsync(TenantA, AccountA);

        var credential = Assert.Single(listed);
        Assert.True(credential.HasSecret);
        Assert.Equal(TenantA, credential.TenantId);
        Assert.Equal(AccountA, credential.LocalAccountId);
    }

    #endregion

    #region AddAsync Tests

    [Fact]
    public async Task AddAsync_TwoKindsForTwoTenants_ListsEachTenantsOwnOnly()
    {
        SetupProtector();
        await AddAccountAsync(TenantA, AccountA, "alice");
        await AddAccountAsync(TenantB, AccountB, "bob");

        Accessor.TenantId = TenantA;
        await AddCredentialAsync(CreateCredential(AccountA, Totp, "a-totp"), Secret);
        await AddCredentialAsync(CreateCredential(AccountA, RecoveryCode, "a-code"), default);
        Accessor.TenantId = TenantB;
        await AddCredentialAsync(CreateCredential(AccountB, Totp, "b-totp"), Secret);
        await AddCredentialAsync(CreateCredential(AccountB, RecoveryCode, "b-code"), default);

        var listedA = await ListAsync(TenantA, AccountA);
        var listedB = await ListAsync(TenantB, AccountB);
        var crossA = await ListAsync(TenantA, AccountB);
        var crossB = await ListAsync(TenantB, AccountA);

        var namesA = listedA.Select(credential => credential.Name).Order().ToList();
        var namesB = listedB.Select(credential => credential.Name).Order().ToList();
        Assert.Equal(["a-code", "a-totp"], namesA);
        Assert.Equal(["b-code", "b-totp"], namesB);
        Assert.Empty(crossA);
        Assert.Empty(crossB);
    }

    [Fact]
    public async Task AddAsync_Secret_StoresOnlyTheEnvelope()
    {
        SetupProtector();
        await AddAccountAsync(TenantA, AccountA, "alice");
        Accessor.TenantId = TenantA;
        await AddCredentialAsync(CreateCredential(AccountA, Totp, "phone"), Secret);

        var entity = await DbContext
            .Set<LocalAccountCredentialEntity>()
            .IgnoreQueryFilters()
            .AsNoTracking()
            .SingleAsync(CancellationToken.None);

        Assert.NotNull(entity.ProtectedSecret);
        Assert.DoesNotContain(SecretText, entity.ProtectedSecret);
        Assert.StartsWith("enc:", entity.ProtectedSecret, StringComparison.Ordinal);

        var listed = await Credentials.GetByAccountAsync(AccountA, CancellationToken.None);
        var credential = Assert.Single(listed);
        Assert.True(credential.HasSecret);
        var writer = new ArrayBufferWriter<byte>();
        var revealed = await Credentials.RevealSecretAsync(
            AccountA,
            credential.CredentialId,
            writer,
            CancellationToken.None
        );
        Assert.True(revealed);
        var written = writer.WrittenSpan.ToArray();
        Assert.Equal(Secret, written);
    }

    [Fact]
    public async Task AddAsync_TakenExternalId_ReturnsFalse()
    {
        await AddAccountAsync(TenantA, AccountA, "alice");
        Accessor.TenantId = TenantA;
        var first = await AddCredentialAsync(
            CreateCredential(AccountA, Totp, "first", externalId: "device-1"),
            default
        );

        var second = await AddCredentialAsync(
            CreateCredential(AccountA, Totp, "second", externalId: "device-1"),
            default
        );

        Assert.True(first);
        Assert.False(second);
        var listed = await Credentials.GetByAccountAsync(AccountA, CancellationToken.None);
        var credential = Assert.Single(listed);
        Assert.Equal("first", credential.Name);
    }

    #endregion

    #region UpdateAsync Tests

    [Fact]
    public async Task UpdateAsync_ChangedNameAndLastUse_StoresThem()
    {
        await AddAccountAsync(TenantA, AccountA, "alice");
        Accessor.TenantId = TenantA;
        await AddCredentialAsync(CreateCredential(AccountA, Totp, "phone"), default);
        var listed = await Credentials.GetByAccountAsync(AccountA, CancellationToken.None);
        var read = Assert.Single(listed);
        DbContext.ChangeTracker.Clear();
        var lastUsedWhen = CreatedWhen.AddDays(1);
        var changed = new PersistedLocalAccountCredential
        {
            TenantId = read.TenantId,
            LocalAccountId = read.LocalAccountId,
            CredentialId = read.CredentialId,
            Kind = read.Kind,
            Name = "renamed",
            ExternalId = read.ExternalId,
            CreatedWhen = read.CreatedWhen,
            LastUsedWhen = lastUsedWhen,
            FailureCount = read.FailureCount,
            Data = read.Data,
            ConcurrencyToken = read.ConcurrencyToken,
        };

        await Credentials.UpdateAsync(changed, CancellationToken.None);
        await SaveAndDetachAsync();

        var after = await Credentials.GetByAccountAsync(AccountA, CancellationToken.None);
        var stored = Assert.Single(after);
        Assert.Equal("renamed", stored.Name);
        Assert.Equal(lastUsedWhen, stored.LastUsedWhen);
    }

    #endregion

    #region RemoveAsync Tests

    [Fact]
    public async Task RemoveAsync_OneCredential_LeavesTheOther()
    {
        await AddAccountAsync(TenantA, AccountA, "alice");
        Accessor.TenantId = TenantA;
        await AddCredentialAsync(CreateCredential(AccountA, Totp, "keep"), default);
        await AddCredentialAsync(CreateCredential(AccountA, RecoveryCode, "drop"), default);
        var listed = await Credentials.GetByAccountAsync(AccountA, CancellationToken.None);
        var drop = listed.Single(credential => credential.Name == "drop");
        DbContext.ChangeTracker.Clear();

        await Credentials.RemoveAsync(drop, CancellationToken.None);
        await SaveAndDetachAsync();

        var after = await Credentials.GetByAccountAsync(AccountA, CancellationToken.None);
        var remaining = Assert.Single(after);
        Assert.Equal("keep", remaining.Name);
    }

    [Fact]
    public async Task RemoveAsync_CredentialRemovedSinceTheRead_Throws()
    {
        await AddAccountAsync(TenantA, AccountA, "alice");
        Accessor.TenantId = TenantA;
        await AddCredentialAsync(CreateCredential(AccountA, Totp, "drop"), default);
        var listed = await Credentials.GetByAccountAsync(AccountA, CancellationToken.None);
        var read = Assert.Single(listed);
        DbContext.ChangeTracker.Clear();
        await Credentials.RemoveAsync(read, CancellationToken.None);
        await SaveAndDetachAsync();

        await Assert.ThrowsAsync<StoreConcurrencyException>(async () =>
            await Credentials.RemoveAsync(read, CancellationToken.None)
        );
    }

    #endregion

    #region RemoveAllAsync Tests

    [Fact]
    public async Task RemoveAllAsync_Account_ReturnsAndRemovesEveryCredential()
    {
        await AddAccountAsync(TenantA, AccountA, "alice");
        Accessor.TenantId = TenantA;
        await AddCredentialAsync(CreateCredential(AccountA, Totp, "one"), default);
        await AddCredentialAsync(CreateCredential(AccountA, RecoveryCode, "two"), default);

        var removed = await Credentials.RemoveAllAsync(AccountA, CancellationToken.None);
        await SaveAndDetachAsync();

        var names = removed.Select(credential => credential.Name).Order().ToList();
        Assert.Equal(["one", "two"], names);
        var after = await Credentials.GetByAccountAsync(AccountA, CancellationToken.None);
        Assert.Empty(after);
    }

    #endregion

    #region RevealSecretAsync Tests

    [Fact]
    public async Task RevealSecretAsync_CredentialMovedToAnotherAccount_Throws()
    {
        SetupProtector();
        await AddAccountAsync(TenantA, AccountA, "alice");
        await AddAccountAsync(TenantA, AccountB, "bob");
        Accessor.TenantId = TenantA;
        await AddCredentialAsync(CreateCredential(AccountA, Totp, "phone"), Secret);

        var entity = await DbContext
            .Set<LocalAccountCredentialEntity>()
            .IgnoreQueryFilters()
            .SingleAsync(CancellationToken.None);
        var credentialId = entity.CredentialId;
        var bob = await DbContext
            .Set<LocalAccountEntity>()
            .IgnoreQueryFilters()
            .SingleAsync(x => x.LocalAccountId == AccountB, CancellationToken.None);
        DbContext.Entry(entity).Property(x => x.LocalAccountId).CurrentValue = bob.Id;
        await SaveAndDetachAsync();

        var writer = new ArrayBufferWriter<byte>();
        await Assert.ThrowsAsync<CryptographicException>(async () =>
            await Credentials.RevealSecretAsync(
                AccountB,
                credentialId,
                writer,
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task RevealSecretAsync_CredentialOfAnotherKind_Throws()
    {
        SetupProtector();
        await AddAccountAsync(TenantA, AccountA, "alice");
        Accessor.TenantId = TenantA;
        await AddCredentialAsync(CreateCredential(AccountA, Totp, "phone"), Secret);

        var entity = await DbContext
            .Set<LocalAccountCredentialEntity>()
            .IgnoreQueryFilters()
            .SingleAsync(CancellationToken.None);
        var credentialId = entity.CredentialId;
        DbContext.Entry(entity).Property(x => x.Kind).CurrentValue = RecoveryCode;
        await SaveAndDetachAsync();

        var writer = new ArrayBufferWriter<byte>();
        await Assert.ThrowsAsync<CryptographicException>(async () =>
            await Credentials.RevealSecretAsync(
                AccountA,
                credentialId,
                writer,
                CancellationToken.None
            )
        );
    }

    #endregion

    #region ExportAsync and ImportAsync Tests

    [Fact]
    public async Task ExportAsync_ThenImportAsync_CarriesTheCredentials()
    {
        SetupProtector();
        await AddAccountAsync(TenantA, AccountA, "alice");
        Accessor.TenantId = TenantA;
        await AddCredentialAsync(
            CreateCredential(AccountA, Totp, "phone", externalId: "device-1"),
            Secret
        );
        var records = await Store.ExportAsync(ConnectionA, CancellationToken.None);
        DbContext.ChangeTracker.Clear();

        Accessor.TenantId = TenantB;
        await Store.ImportAsync(ConnectionB, records, CancellationToken.None);
        await SaveAndDetachAsync();

        var listed = await Credentials.GetByAccountAsync(AccountA, CancellationToken.None);
        var credential = Assert.Single(listed);
        Assert.Equal(TenantB, credential.TenantId);
        Assert.Equal(Totp, credential.Kind);
        Assert.Equal("phone", credential.Name);
        Assert.Equal("device-1", credential.ExternalId);
        Assert.True(credential.HasSecret);
        var writer = new ArrayBufferWriter<byte>();
        var revealed = await Credentials.RevealSecretAsync(
            AccountA,
            credential.CredentialId,
            writer,
            CancellationToken.None
        );
        Assert.True(revealed);
        var written = writer.WrittenSpan.ToArray();
        Assert.Equal(Secret, written);
    }

    #endregion
}
