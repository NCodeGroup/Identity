// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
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

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Accounts.Protection;

public sealed class LocalAccountCredentialValueSourceTests : IAsyncLifetime
{
    private const string TenantA = "tenant-a";
    private const string TenantB = "tenant-b";
    private const string AccountA = "account-a";
    private const string AccountB = "account-b";

    private static Guid OldKey { get; } = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static Guid NewKey { get; } = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private MockRepository MockRepository { get; } = new(MockBehavior.Strict);
    private ServiceProvider Provider { get; }
    private OpenIdDbContext DbContext { get; }
    private TestAmbientTenantAccessor Accessor { get; }
    private FakeProtectorProvider ProtectorProvider { get; } = new();
    private LocalAccountStore Store { get; }
    private ILocalAccountCredentialStore Credentials => Store;
    private LocalAccountCredentialValueSource Source { get; }
    private Mock<IStoreManager> StoreManager { get; }
    private Mock<IStoreManagerFactory> StoreManagerFactory { get; }

    public LocalAccountCredentialValueSourceTests()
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

        Store = new LocalAccountStore(
            MockRepository.Create<IStoreProvider>().Object,
            keyGenerator,
            TestPageCursorProtector.Instance,
            new PlainPasswordHasher(),
            ProtectorProvider,
            DbContext
        );

        StoreManager = MockRepository.Create<IStoreManager>();
        StoreManagerFactory = MockRepository.Create<IStoreManagerFactory>();

        Source = new LocalAccountCredentialValueSource(
            StoreManagerFactory.Object,
            Accessor,
            ProtectorProvider
        );
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        MockRepository.Verify();
        await DbContext.DisposeAsync();
        await Provider.DisposeAsync();
    }

    #region Helpers

    private void SetupStoreManagerFactory()
    {
        StoreManagerFactory
            .Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(StoreManager.Object)
            .Verifiable();
        StoreManager
            .Setup(x => x.GetService(typeof(OpenIdDbContext)))
            .Returns(DbContext)
            .Verifiable();
        StoreManager.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask).Verifiable();
    }

    private void SetupSaveChanges() =>
        StoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(async (CancellationToken token) => await DbContext.SaveChangesAsync(token))
            .Verifiable();

    private async ValueTask AddCredentialAsync(
        string tenantId,
        string accountId,
        string name,
        Guid activeKey,
        CancellationToken cancellationToken = default
    )
    {
        Accessor.TenantId = tenantId;
        ProtectorProvider.ActiveKey = activeKey;

        var account = new PersistedLocalAccount
        {
            TenantId = tenantId,
            ConnectionId = TestOpenIdDbContextSetup.LocalConnectionId(tenantId),
            LocalAccountId = accountId,
            UserName = accountId,
            DisplayName = accountId,
            Email = $"{accountId}@example.com",
            EmailVerified = true,
            IsEnabled = true,
            Claims = [],
            ConcurrencyToken = string.Empty,
        };
        await Store.AddAsync(account, "password"u8.ToArray(), cancellationToken);
        await DbContext.SaveChangesAsync(cancellationToken);

        var credential = new PersistedLocalAccountCredential
        {
            TenantId = string.Empty,
            LocalAccountId = accountId,
            CredentialId = string.Empty,
            Kind = "totp",
            Name = name,
            ExternalId = null,
            CreatedWhen = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            Data = JsonElement.Parse("{}"),
            ConcurrencyToken = string.Empty,
        };
        await Credentials.AddAsync(credential, "JBSWY3DPEHPK3PXP"u8.ToArray(), cancellationToken);
        await DbContext.SaveChangesAsync(cancellationToken);
        DbContext.ChangeTracker.Clear();
    }

    private async ValueTask<List<string?>> GetEnvelopesAsync(
        string tenantId,
        CancellationToken cancellationToken = default
    )
    {
        DbContext.ChangeTracker.Clear();
        return await DbContext
            .Set<LocalAccountCredentialEntity>()
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(entity => entity.NormalizedTenantId == tenantId)
            .OrderBy(entity => entity.Name)
            .Select(entity => entity.ProtectedSecret)
            .ToListAsync(cancellationToken);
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

    // Writes "k-" and the 32 hex digits of a master key before the value the test protector writes, so a rewrap swaps
    // the key at the same length.
    private sealed class FakeProtectorProvider : ISecretProtectorProvider
    {
        public Guid ActiveKey { get; set; } = OldKey;

        public ValueTask<ISecretProtector> GetProtectorAsync(
            SecretOwner owner,
            IReadOnlyCollection<string> protectedValues,
            CancellationToken cancellationToken
        ) => ValueTask.FromResult<ISecretProtector>(new FakeProtector(this, owner));

        public bool TryReadMasterKeyId(ReadOnlySpan<char> protectedValue, out Guid masterKeyId)
        {
            masterKeyId = default;
            return protectedValue.StartsWith("k-", StringComparison.Ordinal)
                && protectedValue.Length >= 34
                && Guid.TryParseExact(protectedValue.Slice(2, 32), "N", out masterKeyId);
        }

        public string GetMasterKeyIdPrefix(Guid masterKeyId) => $"k-{masterKeyId:N}";

        public void Evict(SecretOwner owner) { }

        public void EvictAll() { }
    }

    private sealed class FakeProtector(FakeProtectorProvider provider, SecretOwner owner)
        : ISecretProtector
    {
        private const int KeyLength = 34;

        private TestSecretProtector Inner { get; } = new(owner);

        public SecretOwner Owner => Inner.Owner;

        public int GetProtectedLength(int plaintextLength) =>
            KeyLength + Inner.GetProtectedLength(plaintextLength);

        public int GetMaxPlaintextLength(int protectedLength) =>
            Inner.GetMaxPlaintextLength(protectedLength - KeyLength);

        public void Protect<TWriter>(
            ReadOnlySpan<byte> plaintext,
            SecretProtectionContext context,
            ref TWriter destination
        )
            where TWriter : IBufferWriter<char>, allows ref struct
        {
            Write(provider.GetMasterKeyIdPrefix(provider.ActiveKey), ref destination);
            Inner.Protect(plaintext, context, ref destination);
        }

        public void Unprotect<TWriter>(
            ReadOnlySpan<char> protectedValue,
            SecretProtectionContext context,
            ref TWriter destination
        )
            where TWriter : IBufferWriter<byte>, allows ref struct =>
            Inner.Unprotect(protectedValue[KeyLength..], context, ref destination);

        public void Rewrap<TWriter>(
            ReadOnlySpan<char> protectedValue,
            SecretProtectionContext context,
            ref TWriter destination
        )
            where TWriter : IBufferWriter<char>, allows ref struct
        {
            Write(provider.GetMasterKeyIdPrefix(provider.ActiveKey), ref destination);
            var span = destination.GetSpan(protectedValue.Length - KeyLength);
            protectedValue[KeyLength..].CopyTo(span);
            destination.Advance(protectedValue.Length - KeyLength);
        }

        private static void Write<TWriter>(string text, ref TWriter destination)
            where TWriter : IBufferWriter<char>, allows ref struct
        {
            var span = destination.GetSpan(text.Length);
            text.CopyTo(span);
            destination.Advance(text.Length);
        }
    }

    #endregion

    #region RewrapAsync Tests

    [Fact]
    public async Task RewrapAsync_RowsOfTheKey_ChangesTheirEnvelopesAndCountsThem()
    {
        SetupStoreManagerFactory();
        SetupSaveChanges();
        await AddCredentialAsync(TenantA, AccountA, "one", OldKey);
        await AddCredentialAsync(TenantB, AccountB, "two", OldKey);
        var before = await GetEnvelopesAsync(TenantA);
        var otherBefore = await GetEnvelopesAsync(TenantB);
        ProtectorProvider.ActiveKey = NewKey;

        var result = await Source.RewrapAsync(
            SecretOwner.ForTenant(TenantA),
            new HashSet<Guid> { OldKey },
            CancellationToken.None
        );

        Assert.Equal(new ProtectedValueRewrapResult(1, 0), result);
        var after = await GetEnvelopesAsync(TenantA);
        var envelope = Assert.Single(after);
        Assert.NotEqual(before[0], envelope);
        Assert.StartsWith(
            ProtectorProvider.GetMasterKeyIdPrefix(NewKey),
            envelope,
            StringComparison.Ordinal
        );
        Assert.Equal(otherBefore, await GetEnvelopesAsync(TenantB));
    }

    [Fact]
    public async Task RewrapAsync_TenantWithoutRows_AnswersNone()
    {
        SetupStoreManagerFactory();
        await AddCredentialAsync(TenantB, AccountB, "two", OldKey);

        var result = await Source.RewrapAsync(
            SecretOwner.ForTenant(TenantA),
            new HashSet<Guid> { OldKey },
            CancellationToken.None
        );

        Assert.Equal(ProtectedValueRewrapResult.None, result);
    }

    [Fact]
    public async Task RewrapAsync_PlatformOwner_AnswersNone()
    {
        await AddCredentialAsync(TenantA, AccountA, "one", OldKey);

        var result = await Source.RewrapAsync(
            SecretOwner.Platform,
            new HashSet<Guid> { OldKey },
            CancellationToken.None
        );

        Assert.Equal(ProtectedValueRewrapResult.None, result);
    }

    #endregion

    #region FindReferencedAsync Tests

    [Fact]
    public async Task FindReferencedAsync_TwoKeysAsked_FindsOnlyTheKeyARowNames()
    {
        SetupStoreManagerFactory();
        await AddCredentialAsync(TenantA, AccountA, "one", OldKey);

        var found = await Source.FindReferencedAsync(
            SecretOwner.ForTenant(TenantA),
            new HashSet<Guid> { OldKey, NewKey },
            CancellationToken.None
        );

        Assert.Equal([OldKey], found);
    }

    #endregion
}
