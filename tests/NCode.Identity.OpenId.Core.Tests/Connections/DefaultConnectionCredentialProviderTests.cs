// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.OpenId.Persistence.Tenants;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Secrets.Persistence;
using NCode.Identity.Secrets.Persistence.DataContracts;
using NCode.Identity.Secrets.Persistence.Protection;
using NCode.Identity.Settings;
using NCode.Secrets;
using NCode.Secrets.Keys;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Connections;

public class DefaultConnectionCredentialProviderTests : BaseTests
{
    private const string TenantId = "tenant-1";
    private const string ConnectionId = "connection-1";

    private static DateTimeOffset Now { get; } = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    // A key that records its disposal, as a key type of another package can hold a resource.
    private sealed class DisposableKey(string secretId) : SecretKey, IDisposable
    {
        public override string KeyType => "stub";

        public override KeyMetadata Metadata { get; } = new() { KeyId = secretId };

        public override int KeySizeBits => 256;

        public bool IsDisposed { get; private set; }

        public void Dispose() => IsDisposed = true;
    }

    private Mock<IStoreManagerFactory> MockStoreManagerFactory { get; }
    private Mock<IStoreManager> MockStoreManager { get; }
    private Mock<IConnectionStore> MockStore { get; }
    private Mock<IAmbientTenantAccessor> MockAmbientTenantAccessor { get; }
    private Mock<ISecretProtectorProvider> MockProtectorProvider { get; }
    private Mock<ISecretProtector> MockProtector { get; }
    private Mock<ISecretSerializer> MockSerializer { get; }
    private DefaultConnectionCredentialProvider Provider { get; }

    public DefaultConnectionCredentialProviderTests()
    {
        MockStoreManagerFactory = CreateStrictMock<IStoreManagerFactory>();
        MockStoreManager = CreateStrictMock<IStoreManager>();
        MockStore = CreateStrictMock<IConnectionStore>();
        MockAmbientTenantAccessor = CreateStrictMock<IAmbientTenantAccessor>();
        MockProtectorProvider = CreateStrictMock<ISecretProtectorProvider>();
        MockProtector = CreateStrictMock<ISecretProtector>();
        MockSerializer = CreateStrictMock<ISecretSerializer>();
        Provider = new DefaultConnectionCredentialProvider(
            MockStoreManagerFactory.Object,
            MockAmbientTenantAccessor.Object,
            MockProtectorProvider.Object,
            MockSerializer.Object,
            new FakeTimeProvider(Now)
        );
    }

    #region Helpers

    private ResolvedConnection CreateConnection() =>
        new()
        {
            Connection = new PersistedConnectionBuilder
            {
                TenantId = TenantId,
                ConnectionId = ConnectionId,
            }.BuildSignInProjection(),
            Strategy = CreateStrictMock<IConnectionStrategy>().Object,
            Settings = CreateStrictMock<IReadOnlySettingCollection>().Object,
        };

    // A secret whose instants are hours before or after now.
    private static PersistedSecret CreateSecret(
        string secretId,
        int activates,
        int retires = 10,
        int expires = 20,
        string? use = null,
        int created = -20
    ) =>
        new PersistedSecretBuilder
        {
            SecretId = secretId,
            Use = use,
            EncodedValue = $"value-of-{secretId}",
            CreatedWhen = Now.AddHours(created),
            ActivatesWhen = Now.AddHours(activates),
            RetiresWhen = Now.AddHours(retires),
            ExpiresWhen = Now.AddHours(expires),
        }.Build();

    private void SetupSecrets(PersistedConnectionSecrets? secrets, int times = 1)
    {
        var scope = CreateStrictMock<IDisposable>();
        scope.Setup(x => x.Dispose()).Verifiable(Times.Exactly(times));
        MockAmbientTenantAccessor
            .Setup(x => x.BeginScope(TenantId))
            .Returns(scope.Object)
            .Verifiable(Times.Exactly(times));
        MockStoreManagerFactory
            .Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(MockStoreManager.Object)
            .Verifiable(Times.Exactly(times));
        MockStoreManager
            .Setup(x => x.GetStore<IConnectionStore>())
            .Returns(MockStore.Object)
            .Verifiable();
        MockStoreManager.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask).Verifiable();
        MockStore
            .Setup(x => x.GetSecretsOrDefaultAsync(ConnectionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(secrets)
            .Verifiable(Times.Exactly(times));
    }

    private void SetupSecrets(params PersistedSecret[] secrets)
    {
        var persisted = new PersistedConnectionBuilder
        {
            TenantId = TenantId,
            ConnectionId = ConnectionId,
            Secrets = secrets,
        }.BuildSecrets();
        SetupSecrets(persisted);
    }

    // Only the values of the credentials that fit the use reach the protector provider.
    private void SetupProtector(params string[] secretIds)
    {
        var values = secretIds.Select(secretId => $"value-of-{secretId}").ToList();
        MockProtectorProvider
            .Setup(x =>
                x.GetProtectorAsync(
                    SecretOwner.ForTenant(TenantId),
                    It.Is<IReadOnlyCollection<string>>(actual => actual.SequenceEqual(values)),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(MockProtector.Object)
            .Verifiable();
    }

    private void SetupDeserialize(string secretId, SecretKey? key = null)
    {
        key ??= new DisposableKey(secretId);
        MockSerializer
            .Setup(x =>
                x.DeserializeSecret(
                    MockProtector.Object,
                    It.Is<PersistedSecret>(secret => secret.SecretId == secretId)
                )
            )
            .Returns(key)
            .Verifiable();
    }

    private void SetupUnprotected(params string[] secretIds)
    {
        SetupProtector(secretIds);
        foreach (var secretId in secretIds)
        {
            SetupDeserialize(secretId);
        }
    }

    private static IEnumerable<string?> KeyIds(ConnectionCredentials credentials) =>
        credentials.Keys.Select(key => key.KeyId);

    #endregion

    #region GetActiveAsync Tests

    [Fact]
    public async Task GetActiveAsync_WhenSeveralAreActive_ReturnsTheLastActivatedFirst()
    {
        SetupSecrets(
            CreateSecret("shared", activates: -9, expires: 19),
            // It activated last and expires first, as a replacement with a shorter life does.
            CreateSecret("signing", activates: -1, retires: 1, expires: 2, use: "sig"),
            CreateSecret("upcoming", activates: 1),
            CreateSecret("retired", activates: -5, retires: -1),
            CreateSecret("expired", activates: -5, retires: -3, expires: -2),
            CreateSecret("encryption", activates: -1, use: SecretKeyUses.Encryption)
        );
        SetupUnprotected("signing", "shared");

        using var credentials = await Provider.GetActiveAsync(
            CreateConnection(),
            CancellationToken.None
        );

        Assert.Equal(["signing", "shared"], KeyIds(credentials));
    }

    [Fact]
    public async Task GetActiveAsync_WhenTwoActivateTogether_PrefersTheOneCreatedLast()
    {
        SetupSecrets(
            CreateSecret("a-older", activates: -1, created: -9),
            CreateSecret("c-newer", activates: -1, created: -8),
            CreateSecret("b-newer", activates: -1, created: -8)
        );
        SetupUnprotected("b-newer", "c-newer", "a-older");

        using var credentials = await Provider.GetActiveAsync(
            CreateConnection(),
            CancellationToken.None
        );

        Assert.Equal(["b-newer", "c-newer", "a-older"], KeyIds(credentials));
    }

    [Fact]
    public async Task GetActiveAsync_WhenNoneIsActive_ReturnsNoneAndLoadsNoMasterKey()
    {
        // Strict mocks: no protector setup, so loading a master key would fail the test.
        SetupSecrets(CreateSecret("upcoming", activates: 1));

        using var credentials = await Provider.GetActiveAsync(
            CreateConnection(),
            CancellationToken.None
        );

        Assert.Empty(credentials.Keys);
    }

    [Fact]
    public async Task GetActiveAsync_WhenTheConnectionIsDeleted_ReturnsNone()
    {
        SetupSecrets(secrets: null, times: 1);

        using var credentials = await Provider.GetActiveAsync(
            CreateConnection(),
            CancellationToken.None
        );

        Assert.Empty(credentials.Keys);
    }

    [Fact]
    public async Task GetActiveAsync_WhenCalledTwice_ReadsTheStoreEachTime()
    {
        SetupSecrets(secrets: null, times: 2);
        var connection = CreateConnection();

        using var first = await Provider.GetActiveAsync(connection, CancellationToken.None);
        using var second = await Provider.GetActiveAsync(connection, CancellationToken.None);

        Assert.NotSame(first, second);
    }

    [Fact]
    public async Task GetActiveAsync_WhenACredentialCannotBeUnprotected_DisposesTheOnesReadAndThrows()
    {
        SetupSecrets(
            CreateSecret("readable", activates: -1),
            CreateSecret("unreadable", activates: -2)
        );
        SetupProtector("readable", "unreadable");
        using var readable = new DisposableKey("readable");
        SetupDeserialize("readable", readable);
        MockSerializer
            .Setup(x =>
                x.DeserializeSecret(
                    MockProtector.Object,
                    It.Is<PersistedSecret>(secret => secret.SecretId == "unreadable")
                )
            )
            .Throws(new CryptographicException())
            .Verifiable();

        await Assert.ThrowsAsync<CryptographicException>(async () =>
            await Provider.GetActiveAsync(CreateConnection(), CancellationToken.None)
        );

        Assert.True(readable.IsDisposed);
    }

    #endregion

    #region GetDecryptionKeysAsync Tests

    [Fact]
    public async Task GetDecryptionKeysAsync_ReturnsEveryValidEncryptionKey()
    {
        const string use = SecretKeyUses.Encryption;
        SetupSecrets(
            CreateSecret("retired", activates: -5, retires: -1, use: use),
            CreateSecret("upcoming", activates: 1, use: use),
            CreateSecret("active", activates: -1, use: use),
            CreateSecret("expired", activates: -5, retires: -3, expires: -2, use: use),
            CreateSecret("signing", activates: -1, use: SecretKeyUses.Signature),
            CreateSecret("shared", activates: -1)
        );
        SetupUnprotected("upcoming", "active", "retired");

        using var credentials = await Provider.GetDecryptionKeysAsync(
            CreateConnection(),
            CancellationToken.None
        );

        Assert.Equal(["upcoming", "active", "retired"], KeyIds(credentials));
    }

    #endregion

    #region Dispose Tests

    [Fact]
    public void Dispose_DisposesEachCredentialThatHoldsAResource()
    {
        using var first = new DisposableKey("first");
        using var second = new DisposableKey("second");
        var credentials = new ConnectionCredentials([first, second]);

        credentials.Dispose();

        Assert.True(first.IsDisposed);
        Assert.True(second.IsDisposed);
    }

    #endregion
}
