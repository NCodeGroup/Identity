// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NCode.Buffers;
using NCode.Coordination;
using NCode.Jose;
using NCode.Jose.JsonWebKeys;
using NCode.Secrets;
using NCode.Secrets.KeyMaterial;
using NCode.Secrets.Keys;

namespace NCode.Identity.OpenId.Management.Transfers;

// See ADR-1514.
public sealed class DefaultTenantTransferKeyServiceTests : IAsyncLifetime
{
    private const string Cluster = "test";

    private static DateTimeOffset Start { get; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static Keyspace Keyspace { get; } =
        new(Cluster, DefaultTenantTransferKeyService.KeyspaceSegment);

    private FakeTimeProvider Time { get; } = new(Start);
    private MockRepository MockRepository { get; }
    private Mock<IRecordService> MockRecordService { get; }
    private ServiceProvider ServiceProvider { get; }
    private ServiceProvider CoordinationServices { get; }

    // The nodes of one cell share the data protection key ring.
    private EphemeralDataProtectionProvider DataProtectionProvider { get; } = new();
    private DefaultTenantTransferKeyService Service { get; }

    public DefaultTenantTransferKeyServiceTests()
    {
        MockRepository = new MockRepository(MockBehavior.Strict);
        MockRecordService = MockRepository.Create<IRecordService>();

        // The real key factory makes the keys and the real JSON Web Key projections export them; only the record
        // service is mocked.
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLogging();
        serviceCollection.AddSecretsLibrary().AddJoseLibrary();
        ServiceProvider = serviceCollection.BuildServiceProvider();
        CoordinationServices = CreateCoordinationServices(Time);

        Service = CreateService(MockRecordService.Object);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        MockRepository.Verify();
        await CoordinationServices.DisposeAsync();
        await ServiceProvider.DisposeAsync();
    }

    #region Helpers

    // The in-process coordination provider, whose record service the nodes of one cell share.
    private static ServiceProvider CreateCoordinationServices(TimeProvider timeProvider)
    {
        var binding = new ProviderBinding(InProcessCoordinationBuilderExtensions.ProviderName);
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddSingleton(timeProvider);
        serviceCollection.AddLogging();
        serviceCollection.AddMetrics();
        serviceCollection.AddCoordination(builder =>
            builder.AddInProcessProvider().UseSingleNode().Bind(binding)
        );
        return serviceCollection.BuildServiceProvider();
    }

    // The key is written out here rather than taken from the service, so a change to it fails the test.
    private static CoordinationKey KeyFor(string keyId)
    {
        var keyIdBytes = SecureEncoding.UTF8.GetBytes(keyId);
        var digest = SHA256.HashData(keyIdBytes);
        var encodedDigest = BinaryTextEncoding.EncodeToString(
            digest,
            BinaryTextFormat.Base64UrlStrict
        );
        return Keyspace.CreateKey("tenant-transfer-key", encodedDigest);
    }

    private DefaultTenantTransferKeyService CreateService(IRecordService recordService)
    {
        var secretKeyFactory = ServiceProvider.GetRequiredService<ISecretKeyFactory>();
        var projectionCatalog = ServiceProvider.GetRequiredService<IJsonWebKeyProjectionCatalog>();
        var hostOptions = new CoordinationHostOptions { Cluster = Cluster };
        var options = Options.Create(hostOptions);
        return new DefaultTenantTransferKeyService(
            secretKeyFactory,
            projectionCatalog,
            DataProtectionProvider,
            recordService,
            options
        );
    }

    // A node over the in-process provider's record service.
    private DefaultTenantTransferKeyService CreateNode()
    {
        var recordService = CoordinationServices.GetRequiredService<IRecordService>();
        return CreateService(recordService);
    }

    private sealed class StoredValue
    {
        public CoordinationKey? Key { get; set; }
        public byte[]? Bytes { get; set; }
        public RecordLifetime? Lifetime { get; set; }
    }

    private void SetupCreateResult(RecordWriteResult result, StoredValue? stored)
    {
        MockRecordService
            .Setup(x =>
                x.CreateAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<RecordLifetime>(),
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (
                    CoordinationKey key,
                    ReadOnlyMemory<byte> value,
                    RecordLifetime lifetime,
                    OperationOptions? _,
                    CancellationToken _
                ) =>
                {
                    if (stored is null)
                    {
                        return;
                    }

                    stored.Key = key;
                    stored.Bytes = value.ToArray();
                    stored.Lifetime = lifetime;
                }
            )
            .ReturnsAsync(result)
            .Verifiable();
    }

    private StoredValue SetupCreate()
    {
        var stored = new StoredValue();
        var revision = new Revision(1);
        var result = RecordWriteResult.Written(revision);
        SetupCreateResult(result, stored);
        return stored;
    }

    // The record service hands out the stored record under its key.
    private void SetupTake(StoredValue stored)
    {
        var revision = new Revision(1);
        MockRecordService
            .Setup(x =>
                x.TakeAsync(It.IsAny<CoordinationKey>(), null, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(
                (CoordinationKey key, OperationOptions? _, CancellationToken _) =>
                    key.Equals(stored.Key)
                        ? new StoredRecord(key, stored.Bytes, revision)
                        : (StoredRecord?)null
            )
            .Verifiable();
    }

    private void SetupTakeResult(CoordinationKey key, StoredRecord? record)
    {
        MockRecordService
            .Setup(x => x.TakeAsync(key, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(record)
            .Verifiable();
    }

    #endregion

    #region CreateAsync Tests

    [Fact]
    public async Task CreateAsync_Always_ReturnsThePublicP256KeyUnderARandomKeyId()
    {
        SetupCreate();

        var transferKey = await Service.CreateAsync(CancellationToken.None);

        Assert.Equal(
            16,
            BinaryTextEncoding
                .DecodeToArray(transferKey.KeyId, BinaryTextFormat.Base64UrlStrict)
                .Length
        );
        var jwk = transferKey.Jwk;
        Assert.Equal("EC", jwk.GetProperty("kty").GetString());
        Assert.Equal("P-256", jwk.GetProperty("crv").GetString());
        Assert.Equal(transferKey.KeyId, jwk.GetProperty("kid").GetString());
        Assert.Equal("enc", jwk.GetProperty("use").GetString());
        Assert.Equal("ECDH-ES+A256KW", jwk.GetProperty("alg").GetString());
        Assert.False(jwk.TryGetProperty("d", out _));
    }

    [Fact]
    public async Task CreateAsync_Always_StoresTheProtectedKeyForOneHourUnderItsKeyId()
    {
        var stored = SetupCreate();

        var transferKey = await Service.CreateAsync(CancellationToken.None);

        var expectedKey = KeyFor(transferKey.KeyId);
        var oneHour = TimeSpan.FromHours(1);
        var expectedTimeToLive = new TimeToLive(oneHour);
        Assert.Equal(expectedKey, stored.Key);
        Assert.Equal(expectedTimeToLive, stored.Lifetime?.TimeToLive);

        // The stored bytes are protected, so they are no PKCS#8 private key.
        Assert.NotNull(stored.Bytes);
        using var ecdh = ECDiffieHellman.Create();
        Assert.ThrowsAny<CryptographicException>(() =>
            ecdh.ImportPkcs8PrivateKey(stored.Bytes, out _)
        );
    }

    [Fact]
    public async Task CreateAsync_Twice_ReturnsDifferentKeyIds()
    {
        SetupCreate();

        var first = await Service.CreateAsync(CancellationToken.None);
        var second = await Service.CreateAsync(CancellationToken.None);

        Assert.NotEqual(first.KeyId, second.KeyId);
    }

    [Fact]
    public async Task CreateAsync_WhenTheKeyIdIsAlreadyStored_Throws()
    {
        SetupCreateResult(RecordWriteResult.Conflict, stored: null);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Service.CreateAsync(CancellationToken.None)
        );
    }

    #endregion

    #region TakeAsync Tests

    [Fact]
    public async Task TakeAsync_AfterCreate_ReturnsThePrivateKeyOfTheIssuedPublicKey()
    {
        var stored = SetupCreate();
        SetupTake(stored);
        var transferKey = await Service.CreateAsync(CancellationToken.None);

        var secretKey = await Service.TakeAsync(transferKey.KeyId, CancellationToken.None);

        var eccKey = Assert.IsAssignableFrom<EccSecretKey>(secretKey);
        Assert.Equal(transferKey.KeyId, eccKey.KeyId);
        Assert.Equal("enc", eccKey.Metadata.Use);
        Assert.Equal("ECDH-ES+A256KW", eccKey.Metadata.Algorithm);
        using var ecdh = eccKey.ExportECDiffieHellman();
        var parameters = ecdh.ExportParameters(includePrivateParameters: true);
        Assert.NotNull(parameters.D);
        Assert.Equal(
            transferKey.Jwk.GetProperty("x").GetString(),
            BinaryTextEncoding.EncodeToString(parameters.Q.X!, BinaryTextFormat.Base64UrlStrict)
        );
        Assert.Equal(
            transferKey.Jwk.GetProperty("y").GetString(),
            BinaryTextEncoding.EncodeToString(parameters.Q.Y!, BinaryTextFormat.Base64UrlStrict)
        );
    }

    [Fact]
    public async Task TakeAsync_WhenTheKeyIdIsUnknown_ReturnsNone()
    {
        var key = KeyFor("unknown");
        SetupTakeResult(key, record: null);

        var secretKey = await Service.TakeAsync("unknown", CancellationToken.None);

        Assert.Null(secretKey);
    }

    [Fact]
    public async Task TakeAsync_WhenTheKeyIdIsOversized_ReturnsNone()
    {
        var keyId = new string('k', 1_000_000);
        SetupTakeResult(KeyFor(keyId), record: null);

        var secretKey = await Service.TakeAsync(keyId, CancellationToken.None);

        Assert.Null(secretKey);
    }

    [Fact]
    public async Task TakeAsync_WhenTheStoredValueIsNotProtectedByTheService_ReturnsNone()
    {
        var key = KeyFor("kid-1");
        var revision = new Revision(1);
        var record = new StoredRecord(key, new byte[] { 1, 2, 3, 4 }, revision);
        SetupTakeResult(key, record);

        var secretKey = await Service.TakeAsync("kid-1", CancellationToken.None);

        Assert.Null(secretKey);
    }

    [Fact]
    public async Task TakeAsync_WhenTheKeyIdIsEmpty_Throws()
    {
        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await Service.TakeAsync(string.Empty, CancellationToken.None)
        );
    }

    [Fact]
    public async Task TakeAsync_OnTwoNodes_ReturnsTheKeyOnce()
    {
        var first = CreateNode();
        var second = CreateNode();
        var transferKey = await first.CreateAsync(CancellationToken.None);

        var firstTake = first.TakeAsync(transferKey.KeyId, CancellationToken.None);
        var secondTake = second.TakeAsync(transferKey.KeyId, CancellationToken.None);
        var firstTask = firstTake.AsTask();
        var secondTask = secondTake.AsTask();
        var taken = await Task.WhenAll(firstTask, secondTask);

        var secretKey = Assert.Single(taken, key => key is not null);
        Assert.NotNull(secretKey);
        Assert.Equal(transferKey.KeyId, secretKey.KeyId);
    }

    [Fact]
    public async Task TakeAsync_AfterTheLifetime_ReturnsNone()
    {
        var first = CreateNode();
        var second = CreateNode();
        var transferKey = await first.CreateAsync(CancellationToken.None);
        var oneHour = TimeSpan.FromHours(1);
        Time.Advance(oneHour);

        var secretKey = await second.TakeAsync(transferKey.KeyId, CancellationToken.None);

        Assert.Null(secretKey);
    }

    #endregion
}
