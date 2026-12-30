// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Formats.Asn1;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Moq;
using NCode.Buffers;
using NCode.Identity.OpenId.Client.KeyRings;
using NCode.Identity.OpenId.Client.Options;
using NCode.Jose;
using NCode.Secrets;
using NCode.Secrets.Collections;
using NCode.Secrets.Keys;
using NCode.Secrets.RemoteKeys;
using Xunit;

namespace NCode.Identity.OpenId.Client.Tests.KeyRings;

public sealed class ClientKeyRingLoaderTests : BaseTests, IAsyncLifetime
{
    private const string RingName = "ring";

    private DirectoryInfo KeysDirectory { get; } = Directory.CreateTempSubdirectory("client-keys-");

    private FakeRemoteKeyProvider RemoteKeyProvider { get; } = new();

    private ServiceCollection ServiceCollection { get; } = new();

    private ServiceProvider? Provider { get; set; }

    public ClientKeyRingLoaderTests()
    {
        ServiceCollection.AddLogging();
        ServiceCollection.AddSecretsLibrary().AddJoseLibrary();
        ServiceCollection.AddSingleton<IRemoteKeyService>(RemoteKeyProvider);
        ServiceCollection.AddSingleton<IRemoteKeyDescriptorSource>(RemoteKeyProvider);
        ServiceCollection.AddSingleton<ClientKeyRings>();
        ServiceCollection.AddSingleton<ClientRemoteKeyReader>();
        ServiceCollection.AddSingleton<ClientKeyRingLoader>();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (Provider is not null)
            await Provider.DisposeAsync();

        RemoteKeyProvider.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            KeysDirectory.Delete(true);

        base.Dispose(disposing);
    }

    private string WritePem(string fileName, string pem)
    {
        var path = Path.Combine(KeysDirectory.FullName, fileName);
        File.WriteAllText(path, pem, SecureEncoding.UTF8);
        return path;
    }

    private string WriteEcPem(string fileName)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return WritePem(fileName, key.ExportPkcs8PrivateKeyPem());
    }

    private string WriteRsaPem(string fileName)
    {
        using var key = RSA.Create(2048);
        return WritePem(fileName, key.ExportRSAPrivateKeyPem());
    }

    private static ClientRemoteKeyOptions CreateSigningOptions() =>
        new()
        {
            Provider = FakeRemoteKeyProvider.ProviderName,
            KeyId = FakeRemoteKeyProvider.SigningKeyId,
            Algorithm = "ES256",
            SecretType = SecretKeyTypes.Ecc,
            KeySizeBits = 256,
            Curve = "P-256",
        };

    private void AddEnvironment(bool isRead)
    {
        if (isRead)
        {
            var mockEnvironment = CreateStrictMock<IHostEnvironment>();
            mockEnvironment
                .Setup(x => x.ContentRootPath)
                .Returns(KeysDirectory.FullName)
                .Verifiable();
            ServiceCollection.AddSingleton(mockEnvironment.Object);
        }
        else
        {
            ServiceCollection.AddSingleton(CreateStrictMock<IHostEnvironment>().Object);
        }
    }

    private ServiceProvider BuildProvider(ClientKeyRingOptions keyRing)
    {
        AddEnvironment(keyRing.PemFiles is { Count: > 0 });

        var options = new ClientKeyRingsOptions { SectionPath = "Test:KeyRings" };
        options.KeyRings[RingName] = keyRing;
        ServiceCollection.AddSingleton<IOptions<ClientKeyRingsOptions>>(
            Microsoft.Extensions.Options.Options.Create(options)
        );

        Provider = ServiceCollection.BuildServiceProvider();
        return Provider;
    }

    private ServiceProvider BuildProvider(params string[] pemFiles) =>
        BuildProvider(new ClientKeyRingOptions { PemFiles = [.. pemFiles] });

    private static async ValueTask<ISecretKeyCollectionProvider> LoadAsync(
        ServiceProvider provider,
        CancellationToken cancellationToken
    )
    {
        var loader = provider.GetRequiredService<ClientKeyRingLoader>();
        await loader.StartingAsync(cancellationToken);
        return provider.GetRequiredService<ClientKeyRings>().Get(RingName);
    }

    // DSA is a family the key model has no key type for. The key is built by hand, since DSA.Create throws
    // PlatformNotSupportedException on macOS; the key factory reads the algorithm identifier of a PKCS#8 key first and
    // refuses a family it lacks before it reads the key.
    private static string CreateDsaPkcs8Pem()
    {
        const string dsaAlgorithm = "1.2.840.10040.4.1";

        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteInteger(0);
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier(dsaAlgorithm);
            }

            writer.WriteOctetString([0x02, 0x01, 0x01]);
        }

        var der = writer.Encode();
        return PemEncoding.WriteString("PRIVATE KEY", der);
    }

    #region StartingAsync Tests

    [Fact]
    public async Task StartingAsync_WithAnEcPem_HoldsAKeyNamedAfterTheFile()
    {
        var path = WriteEcPem("signing-1.pem");
        var provider = BuildProvider(path);

        var keyRing = await LoadAsync(provider, CancellationToken.None);

        var key = Assert.Single(keyRing.Collection);
        Assert.Equal("signing-1", key.KeyId);
        Assert.IsAssignableFrom<EccSecretKey>(key);
    }

    [Fact]
    public async Task StartingAsync_WithAnRsaPem_HoldsAKeyNamedAfterTheFile()
    {
        var path = WriteRsaPem("signing-2.key");
        var provider = BuildProvider(path);

        var keyRing = await LoadAsync(provider, CancellationToken.None);

        var key = Assert.Single(keyRing.Collection);
        Assert.Equal("signing-2", key.KeyId);
        Assert.IsAssignableFrom<RsaSecretKey>(key);
    }

    [Fact]
    public async Task StartingAsync_WithASec1EcPem_HoldsAKeyNamedAfterTheFile()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var path = WritePem("sec1.pem", ecdsa.ExportECPrivateKeyPem());
        var provider = BuildProvider(path);

        var keyRing = await LoadAsync(provider, CancellationToken.None);

        var key = Assert.Single(keyRing.Collection);
        Assert.Equal("sec1", key.KeyId);
        Assert.IsAssignableFrom<EccSecretKey>(key);
    }

    [Fact]
    public async Task StartingAsync_WithAnRsaPkcs8Pem_HoldsAKeyNamedAfterTheFile()
    {
        using var rsa = RSA.Create(2048);
        var pem = rsa.ExportPkcs8PrivateKeyPem();
        var path = WritePem("pkcs8-rsa.pem", pem);
        var provider = BuildProvider(path);

        var keyRing = await LoadAsync(provider, CancellationToken.None);

        var key = Assert.Single(keyRing.Collection);
        Assert.Equal("pkcs8-rsa", key.KeyId);
        Assert.IsAssignableFrom<RsaSecretKey>(key);
    }

    [Fact]
    public async Task StartingAsync_WithAnEncryptedPem_ThrowsNamingTheKeyRing()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pbeParameters = new PbeParameters(
            PbeEncryptionAlgorithm.Aes256Cbc,
            HashAlgorithmName.SHA256,
            iterationCount: 1000
        );
        var pem = ecdsa.ExportEncryptedPkcs8PrivateKeyPem("password", pbeParameters);
        var path = WritePem("encrypted.pem", pem);
        var provider = BuildProvider(path);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await LoadAsync(provider, CancellationToken.None)
        );

        Assert.StartsWith($"The key ring '{RingName}' cannot read '{path}':", exception.Message);
    }

    [Fact]
    public async Task StartingAsync_WithTwoPrivateKeysInOneFile_ThrowsNamingTheKeyRing()
    {
        using var first = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var second = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pem = first.ExportPkcs8PrivateKeyPem() + "\n" + second.ExportPkcs8PrivateKeyPem();
        var path = WritePem("two-keys.pem", pem);
        var provider = BuildProvider(path);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await LoadAsync(provider, CancellationToken.None)
        );

        Assert.StartsWith($"The key ring '{RingName}' cannot read '{path}':", exception.Message);
    }

    [Fact]
    public async Task StartingAsync_WithAPublicKeyBesideThePrivateKey_HoldsThePrivateKey()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pem = ecdsa.ExportPkcs8PrivateKeyPem() + "\n" + ecdsa.ExportSubjectPublicKeyInfoPem();
        var path = WritePem("with-public-key.pem", pem);
        var provider = BuildProvider(path);

        var keyRing = await LoadAsync(provider, CancellationToken.None);

        var key = Assert.Single(keyRing.Collection);
        Assert.Equal("with-public-key", key.KeyId);
        Assert.IsAssignableFrom<EccSecretKey>(key);
    }

    [Fact]
    public async Task StartingAsync_WithAKeyOfAFamilyTheKeyModelLacks_ThrowsNamingTheKeyRing()
    {
        var pem = CreateDsaPkcs8Pem();
        var path = WritePem("dsa.pem", pem);
        var provider = BuildProvider(path);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await LoadAsync(provider, CancellationToken.None)
        );

        Assert.StartsWith($"The key ring '{RingName}' cannot read '{path}':", exception.Message);
        Assert.IsAssignableFrom<NotSupportedException>(exception.InnerException);
    }

    [Fact]
    public async Task StartingAsync_WithARelativePath_ResolvesItAgainstTheContentRoot()
    {
        WriteEcPem("relative.pem");
        var provider = BuildProvider("relative.pem");

        var keyRing = await LoadAsync(provider, CancellationToken.None);

        var key = Assert.Single(keyRing.Collection);
        Assert.Equal("relative", key.KeyId);
    }

    [Fact]
    public async Task StartingAsync_WithAnAbsolutePath_ReadsTheFileAsGiven()
    {
        var otherDirectory = Directory.CreateTempSubdirectory("client-other-keys-");
        try
        {
            var absolute = Path.Combine(otherDirectory.FullName, "absolute.pem");
            using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllText(absolute, ecdsa.ExportPkcs8PrivateKeyPem(), SecureEncoding.UTF8);
            var provider = BuildProvider(absolute);

            var keyRing = await LoadAsync(provider, CancellationToken.None);

            var key = Assert.Single(keyRing.Collection);
            Assert.Equal("absolute", key.KeyId);
        }
        finally
        {
            otherDirectory.Delete(true);
        }
    }

    [Fact]
    public async Task StartingAsync_WithSeveralFiles_HoldsEveryKey()
    {
        var provider = BuildProvider(WriteEcPem("first.pem"), WriteRsaPem("second.pem"));

        var keyRing = await LoadAsync(provider, CancellationToken.None);

        Assert.Equal(2, keyRing.Collection.Count);
        Assert.True(keyRing.Collection.TryGetByKeyId("first", out _));
        Assert.True(keyRing.Collection.TryGetByKeyId("second", out _));
    }

    [Fact]
    public async Task StartingAsync_WithAFileThatIsNoKey_ThrowsNamingTheKeyRing()
    {
        var path = WritePem("not-a-key.pem", "this is not a PEM file");
        var provider = BuildProvider(path);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await LoadAsync(provider, CancellationToken.None)
        );

        Assert.Equal(
            $"The key ring '{RingName}' cannot read '{path}': it holds no PEM-encoded private key that the key factory reads, or more than one.",
            exception.Message
        );
    }

    [Fact]
    public async Task StartingAsync_WithARemoteKey_HoldsItsPublicHalf()
    {
        var provider = BuildProvider(
            new ClientKeyRingOptions { RemoteKeys = { ["client-sig"] = CreateSigningOptions() } }
        );

        var keyRing = await LoadAsync(provider, CancellationToken.None);

        var key = Assert.Single(keyRing.Collection);
        Assert.Equal("client-sig", key.KeyId);
        Assert.IsAssignableFrom<IRemoteSecretKey>(key);
        Assert.Equal(SecretKeyUses.Signature, key.Metadata.Use);
        Assert.Equal(1, RemoteKeyProvider.SignatureCount);
    }

    [Fact]
    public async Task StartingAsync_WithPemFilesAndRemoteKeys_HoldsEveryKey()
    {
        var provider = BuildProvider(
            new ClientKeyRingOptions
            {
                PemFiles = [WriteEcPem("local.pem")],
                RemoteKeys = { ["client-sig"] = CreateSigningOptions() },
            }
        );

        var keyRing = await LoadAsync(provider, CancellationToken.None);

        Assert.Equal(2, keyRing.Collection.Count);
        Assert.True(keyRing.Collection.TryGetByKeyId("local", out var local));
        Assert.IsAssignableFrom<EccSecretKey>(local);
        Assert.True(keyRing.Collection.TryGetByKeyId("client-sig", out var remote));
        Assert.IsAssignableFrom<IRemoteSecretKey>(remote);
    }

    [Fact]
    public async Task StartingAsync_WithARemoteKeyThatCannotBeRead_ThrowsNamingTheKeyRing()
    {
        var remoteKey = CreateSigningOptions();
        remoteKey.KeyId = "kms-missing";
        var provider = BuildProvider(
            new ClientKeyRingOptions { RemoteKeys = { ["client-sig"] = remoteKey } }
        );

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await LoadAsync(provider, CancellationToken.None)
        );

        Assert.Contains("'client-sig'", exception.Message);
        Assert.Contains($"'{RingName}'", exception.Message);
        Assert.IsType<CryptographicException>(exception.InnerException);
    }

    [Fact]
    public async Task StartingAsync_WithNullPemFilesAndARemoteKey_HoldsTheRemoteKey()
    {
        var provider = BuildProvider(
            new ClientKeyRingOptions
            {
                PemFiles = null!,
                RemoteKeys = { ["client-sig"] = CreateSigningOptions() },
            }
        );

        var keyRing = await LoadAsync(provider, CancellationToken.None);

        var key = Assert.Single(keyRing.Collection);
        Assert.Equal("client-sig", key.KeyId);
        Assert.IsAssignableFrom<IRemoteSecretKey>(key);
    }

    [Fact]
    public async Task StartingAsync_WithAPemFileAndNullRemoteKeys_HoldsThePemKey()
    {
        var provider = BuildProvider(
            new ClientKeyRingOptions { PemFiles = [WriteEcPem("local.pem")], RemoteKeys = null! }
        );

        var keyRing = await LoadAsync(provider, CancellationToken.None);

        var key = Assert.Single(keyRing.Collection);
        Assert.Equal("local", key.KeyId);
    }

    [Fact]
    public async Task StartingAsync_WhenALaterRemoteKeyFails_DisposesTheKeysReadBefore()
    {
        var mockResolver = CreateStrictMock<IRemoteKeyResolver>();
        var mockProver = CreateStrictMock<IRemoteKeyProver>();
        ServiceCollection.AddSingleton(mockResolver.Object);
        ServiceCollection.AddSingleton(mockProver.Object);

        var resolution = new RemoteKeyResolution
        {
            Services = RemoteKeyProvider.CreateServices(),
            Algorithm = RemoteKeyProvider.Algorithms.Single(row => row.Algorithm == "ES256"),
        };
        var readKey = new DisposableSecretKey(new KeyMetadata { KeyId = "a-read" });

        mockResolver
            .Setup(x => x.Resolve(It.IsAny<RemoteKeyAlgorithmSelector>()))
            .Returns(resolution)
            .Verifiable();
        mockResolver
            .Setup(x =>
                x.ReadKeyAsync(
                    It.IsAny<RemoteKeyBinding>(),
                    It.Is<KeyMetadata>(m => m.KeyId == "a-read"),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(new ValueTask<SecretKey>(readKey))
            .Verifiable();
        mockResolver
            .Setup(x =>
                x.ReadKeyAsync(
                    It.IsAny<RemoteKeyBinding>(),
                    It.Is<KeyMetadata>(m => m.KeyId == "b-failing"),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(() =>
                ValueTask.FromException<SecretKey>(
                    new CryptographicException("The key is not held.")
                )
            )
            .Verifiable();
        mockProver
            .Setup(x => x.ProveAsync(readKey, It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var provider = BuildProvider(
            new ClientKeyRingOptions
            {
                RemoteKeys =
                {
                    ["a-read"] = CreateSigningOptions(),
                    ["b-failing"] = CreateSigningOptions(),
                },
            }
        );

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await LoadAsync(provider, CancellationToken.None)
        );

        Assert.True(readKey.IsDisposed);
        Assert.Throws<InvalidOperationException>(() =>
            provider.GetRequiredService<ClientKeyRings>().Get(RingName)
        );
    }

    #endregion

    #region PrepareAsync Tests

    [Fact]
    public async Task PrepareAsync_BeforeTheHostStarts_LoadsTheKeyRings()
    {
        var path = WriteEcPem("prepared.pem");
        var provider = BuildProvider(path);
        var loader = provider.GetRequiredService<ClientKeyRingLoader>();

        await loader.PrepareAsync(CancellationToken.None);

        var keyRing = provider.GetRequiredService<ClientKeyRings>().Get(RingName);
        var key = Assert.Single(keyRing.Collection);
        Assert.Equal("prepared", key.KeyId);
    }

    [Fact]
    public async Task PrepareAsync_ThenStartingAsync_LoadsTheKeyRingsOnce()
    {
        var path = WriteEcPem("once.pem");
        var provider = BuildProvider(path);
        var loader = provider.GetRequiredService<ClientKeyRingLoader>();

        await loader.PrepareAsync(CancellationToken.None);
        await loader.StartingAsync(CancellationToken.None);
        await loader.PrepareAsync(CancellationToken.None);

        var keyRing = provider.GetRequiredService<ClientKeyRings>().Get(RingName);
        Assert.Single(keyRing.Collection);
    }

    #endregion
}
