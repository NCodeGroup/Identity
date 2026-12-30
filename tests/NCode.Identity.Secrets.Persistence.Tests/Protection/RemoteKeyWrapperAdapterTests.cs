// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using NCode.Buffers;
using NCode.Identity.Secrets.KeyWrapping;
using NCode.Identity.Secrets.Options;
using NCode.Identity.Secrets.Persistence.Options;
using NCode.Secrets;
using NCode.Secrets.RemoteKeys;

namespace NCode.Identity.Secrets.Persistence.Protection;

public class RemoteKeyWrapperAdapterTests
{
    private const string RootKeyId = "key/eu-west-1/root";

    private static byte[] Key { get; } = [1, 2, 3, 4, 5, 6, 7, 8];

    private static byte[] Context { get; } = "root-context"u8.ToArray();

    private FakeRemoteKeyWrapper Wrapper { get; } = new();

    private SecretProtectionOptions ProtectionOptions { get; } = new() { RootKeyId = RootKeyId };

    private KeyResidencyOptions ResidencyOptions { get; } = new();

    private RemoteKeyWrapperAdapter CreateAdapter() =>
        new(
            Wrapper,
            Microsoft.Extensions.Options.Options.Create(ProtectionOptions),
            Microsoft.Extensions.Options.Options.Create(ResidencyOptions)
        );

    private static async ValueTask<byte[]> UnwrapAsync(
        RemoteKeyWrapperAdapter adapter,
        WrappedKey wrappedKey,
        KeyAccess? access,
        CancellationToken cancellationToken
    )
    {
        var destination = BufferFactory.CreateArrayBufferWriter();
        if (access is null)
            await adapter.UnwrapAsync(wrappedKey, Context, destination, cancellationToken);
        else
            await adapter.UnwrapAsync(wrappedKey, access, Context, destination, cancellationToken);

        return destination.WrittenSpan.ToArray();
    }

    #region Name Property Tests

    [Fact]
    public void Name_WhenCreated_ReturnsTheNameOfTheWrappedService()
    {
        var adapter = CreateAdapter();

        Assert.Equal(FakeRemoteKeyWrapper.WrapperName, adapter.Name);
    }

    #endregion

    #region GetConfigurationFailures Tests

    [Fact]
    public void GetConfigurationFailures_WithAKeyTheServiceAccepts_IsEmpty()
    {
        var adapter = CreateAdapter();

        Assert.Empty(adapter.GetConfigurationFailures());
    }

    [Fact]
    public void GetConfigurationFailures_WithoutARootKeyId_ReportsTheSetting()
    {
        ProtectionOptions.RootKeyId = null;
        var adapter = CreateAdapter();

        var failure = Assert.Single(adapter.GetConfigurationFailures());

        Assert.StartsWith(
            "SecretProtection:RootKeyId is required",
            failure,
            StringComparison.Ordinal
        );
        Assert.Contains(FakeRemoteKeyWrapper.WrapperName, failure, StringComparison.Ordinal);
    }

    [Fact]
    public void GetConfigurationFailures_WithAKeyTheServiceRejects_ReportsTheServicesFailure()
    {
        ProtectionOptions.RootKeyId = "not-a-key";
        var adapter = CreateAdapter();

        var failure = Assert.Single(adapter.GetConfigurationFailures());

        Assert.Equal(
            "SecretProtection:RootKeyId is not a key that 'fake-kms' accepts: The key identifier does not start with 'key/'.",
            failure
        );
    }

    [Fact]
    public void GetConfigurationFailures_WithARootKeyOutsideTheCloudRegions_ReportsTheRegion()
    {
        ResidencyOptions.CloudRegions = ["us-east-1"];
        var adapter = CreateAdapter();

        var failure = Assert.Single(adapter.GetConfigurationFailures());

        Assert.Contains("'eu-west-1'", failure, StringComparison.Ordinal);
        Assert.Contains("us-east-1", failure, StringComparison.Ordinal);
    }

    #endregion

    #region TryValidateKeyReference Tests

    [Fact]
    public void TryValidateKeyReference_InsideTheCloudRegions_Succeeds()
    {
        ResidencyOptions.CloudRegions = ["eu-west-1"];
        var adapter = CreateAdapter();

        Assert.True(adapter.TryValidateKeyReference(RootKeyId, out _));
    }

    [Fact]
    public void TryValidateKeyReference_WhenTheKeyNamesNoLocation_Succeeds()
    {
        ResidencyOptions.CloudRegions = ["us-east-1"];
        var adapter = CreateAdapter();

        Assert.True(adapter.TryValidateKeyReference("key/alias", out _));
    }

    [Fact]
    public void TryValidateKeyReference_OutsideTheCloudRegions_Fails()
    {
        ResidencyOptions.CloudRegions = ["us-east-1"];
        var adapter = CreateAdapter();

        Assert.False(adapter.TryValidateKeyReference(RootKeyId, out var failure));
        Assert.Equal(
            "names a key in 'eu-west-1', which is not one of the deployment's cloud regions: us-east-1",
            failure
        );
    }

    #endregion

    #region TryValidateAccessIdentity Tests

    [Fact]
    public void TryValidateAccessIdentity_WithAnIdentityTheServiceRejects_ReportsTheServicesFailure()
    {
        var adapter = CreateAdapter();

        Assert.False(adapter.TryValidateAccessIdentity("someone", out var failure));
        Assert.Equal(
            "is not an identity that 'fake-kms' accepts: The identity does not start with 'id-'",
            failure
        );
    }

    [Fact]
    public void TryValidateAccessIdentity_WithAnIdentityTheServiceAccepts_Succeeds()
    {
        var adapter = CreateAdapter();

        Assert.True(adapter.TryValidateAccessIdentity("id-acme", out _));
    }

    #endregion

    #region WrapAsync Tests

    [Fact]
    public async Task WrapAsync_UnderTheRootKey_SendsTheRootKeyTheLabelAndTheContext()
    {
        var adapter = CreateAdapter();

        var wrappedKey = await adapter.WrapAsync(Key, Context, CancellationToken.None);

        var request = Assert.Single(Wrapper.Requests);
        Assert.Equal(RootKeyId, request.KeyId);
        Assert.Null(request.Access);
        Assert.Equal(RemoteKeyWrapperAdapter.ContextLabel, request.Label);
        Assert.Equal(Context, request.Context.ToArray());
        Assert.Equal(FakeRemoteKeyWrapper.WrapperName, wrappedKey.WrapperName);
        Assert.Equal(FakeRemoteKeyWrapper.ReportedPrefix + RootKeyId, wrappedKey.KeyId);
    }

    [Fact]
    public async Task WrapAsync_UnderTheRootKey_RoundTripsThroughUnwrap()
    {
        var adapter = CreateAdapter();

        var wrappedKey = await adapter.WrapAsync(Key, Context, CancellationToken.None);
        var unwrapped = await UnwrapAsync(
            adapter,
            wrappedKey,
            access: null,
            CancellationToken.None
        );

        Assert.Equal(Key, unwrapped);
        Assert.Equal(wrappedKey.KeyId, Wrapper.Requests[^1].KeyId);
    }

    [Fact]
    public async Task WrapAsync_WithoutARootKeyId_Throws()
    {
        ProtectionOptions.RootKeyId = null;
        var adapter = CreateAdapter();

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await adapter.WrapAsync(Key, Context, CancellationToken.None)
        );
        Assert.Empty(Wrapper.Requests);
    }

    [Fact]
    public async Task WrapAsync_WithARootKeyOutsideTheCloudRegions_ThrowsWithoutCallingTheService()
    {
        ResidencyOptions.CloudRegions = ["us-east-1"];
        var adapter = CreateAdapter();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await adapter.WrapAsync(Key, Context, CancellationToken.None)
        );

        Assert.Equal(
            "SecretProtection:RootKeyId names a key in 'eu-west-1', which is not one of the deployment's cloud regions: us-east-1.",
            exception.Message
        );
        Assert.Empty(Wrapper.Requests);
    }

    [Fact]
    public async Task WrapAsync_WhenTheServiceFailsOtherwiseThanOnAWrongKey_PropagatesTheFailureUnchanged()
    {
        var failure = new IOException("The service is unavailable.");
        Wrapper.Failure = failure;
        var adapter = CreateAdapter();

        var exception = await Assert.ThrowsAsync<IOException>(async () =>
            await adapter.WrapAsync(Key, Context, CancellationToken.None)
        );

        Assert.Same(failure, exception);
    }

    [Fact]
    public async Task WrapAsync_UnderAReferencedKeyWithAccess_SendsTheIdentityTheBindingAndTheSessionName()
    {
        var adapter = CreateAdapter();
        var access = new KeyAccess("id-acme", "tenant:acme");
        var referencedKey = new ReferencedKey("key/eu-west-1/acme", access);

        var wrappedKey = await adapter.WrapAsync(
            referencedKey,
            Key,
            Context,
            CancellationToken.None
        );
        var unwrapped = await UnwrapAsync(adapter, wrappedKey, access, CancellationToken.None);

        Assert.Equal(Key, unwrapped);
        Assert.All(
            Wrapper.Requests,
            request =>
            {
                Assert.NotNull(request.Access);
                Assert.Equal("id-acme", request.Access.Identity);
                Assert.Equal("tenant:acme", request.Access.Binding);
                Assert.Equal(RemoteKeyWrapperAdapter.SessionName, request.Access.SessionName);
            }
        );
    }

    [Fact]
    public async Task WrapAsync_UnderAReferencedKeyOutsideTheCloudRegions_Throws()
    {
        ResidencyOptions.CloudRegions = ["us-east-1"];
        var adapter = CreateAdapter();
        var referencedKey = new ReferencedKey("key/eu-west-1/acme", Access: null);

        var exception = await Assert.ThrowsAsync<ArgumentException>(async () =>
            await adapter.WrapAsync(referencedKey, Key, Context, CancellationToken.None)
        );

        Assert.Equal("referencedKey", exception.ParamName);
        Assert.StartsWith(
            "The key reference names a key in 'eu-west-1', which is not one of the deployment's cloud regions: us-east-1.",
            exception.Message,
            StringComparison.Ordinal
        );
        Assert.Empty(Wrapper.Requests);
    }

    [Fact]
    public async Task WrapAsync_UnderAReferencedKeyWithAnIdentityTheServiceRejects_Throws()
    {
        var adapter = CreateAdapter();
        var access = new KeyAccess("someone", "tenant:acme");
        var referencedKey = new ReferencedKey("key/eu-west-1/acme", access);

        var exception = await Assert.ThrowsAsync<ArgumentException>(async () =>
            await adapter.WrapAsync(referencedKey, Key, Context, CancellationToken.None)
        );

        Assert.Equal("referencedKey", exception.ParamName);
        Assert.StartsWith(
            "The access identity is not an identity that 'fake-kms' accepts: The identity does not start with 'id-'.",
            exception.Message,
            StringComparison.Ordinal
        );
        Assert.Empty(Wrapper.Requests);
    }

    #endregion

    #region UnwrapAsync Tests

    [Fact]
    public async Task UnwrapAsync_AfterTheCloudRegionsChange_StillUnwraps()
    {
        var wrappedKey = await CreateAdapter().WrapAsync(Key, Context, CancellationToken.None);
        ResidencyOptions.CloudRegions = ["us-east-1"];

        var unwrapped = await UnwrapAsync(
            CreateAdapter(),
            wrappedKey,
            access: null,
            CancellationToken.None
        );

        Assert.Equal(Key, unwrapped);
    }

    [Fact]
    public async Task UnwrapAsync_WithAKeyTheServiceRejects_Throws()
    {
        var adapter = CreateAdapter();
        var wrappedKey = new WrappedKey
        {
            WrapperName = FakeRemoteKeyWrapper.WrapperName,
            KeyId = "not-a-key",
            Ciphertext = "AQID",
        };

        await Assert.ThrowsAsync<CryptographicException>(async () =>
            await UnwrapAsync(adapter, wrappedKey, access: null, CancellationToken.None)
        );
        Assert.Empty(Wrapper.Requests);
    }

    [Fact]
    public async Task UnwrapAsync_WithAnotherContext_PropagatesTheServicesFailure()
    {
        var adapter = CreateAdapter();
        var wrappedKey = await adapter.WrapAsync(Key, Context, CancellationToken.None);
        var destination = BufferFactory.CreateArrayBufferWriter();

        await Assert.ThrowsAsync<CryptographicException>(async () =>
            await adapter.UnwrapAsync(
                wrappedKey,
                "other-context"u8.ToArray(),
                destination,
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task UnwrapAsync_WhenTheServiceFailsOtherwiseThanOnAWrongKey_PropagatesTheFailureUnchanged()
    {
        var adapter = CreateAdapter();
        var wrappedKey = await adapter.WrapAsync(Key, Context, CancellationToken.None);
        var failure = new IOException("The service did not confirm the integrity of the response.");
        Wrapper.Failure = failure;

        var exception = await Assert.ThrowsAsync<IOException>(async () =>
            await UnwrapAsync(adapter, wrappedKey, access: null, CancellationToken.None)
        );

        Assert.Same(failure, exception);
    }

    #endregion

    #region CreateAll Tests

    [Fact]
    public async Task CreateAll_WithoutACatalog_CreatesNoAdapter()
    {
        await using var serviceProvider = new ServiceCollection().BuildServiceProvider();

        var adapters = RemoteKeyWrapperAdapter.CreateAll(serviceProvider);

        Assert.Empty(adapters);
    }

    [Fact]
    public async Task CreateAll_WithAWrapper_CreatesOneAdapterNamedForTheService()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddSecretsLibrary();
        serviceCollection.AddSingleton<IRemoteKeyService>(Wrapper);
        await using var serviceProvider = serviceCollection.BuildServiceProvider();

        var adapters = RemoteKeyWrapperAdapter.CreateAll(serviceProvider);

        var adapter = Assert.Single(adapters);
        Assert.IsType<RemoteKeyWrapperAdapter>(adapter);
        Assert.Equal(FakeRemoteKeyWrapper.WrapperName, adapter.Name);
    }

    #endregion

    // A key management service whose keys are named key/<location>/<name>: it "wraps" by appending the context to the
    // key, refuses to unwrap under another context, and fails every call with Failure once it is set.
    private sealed class FakeRemoteKeyWrapper : IRemoteKeyWrapper
    {
        public const string WrapperName = "fake-kms";

        public const string ReportedPrefix = "reported:";

        public List<RemoteKeyWrapRequest> Requests { get; } = [];

        public Exception? Failure { get; set; }

        public string Name => WrapperName;

        public bool BindsContext => true;

        public bool TryValidateKeyId(string keyId, [NotNullWhen(false)] out string? failure)
        {
            var bare = keyId.StartsWith(ReportedPrefix, StringComparison.Ordinal)
                ? keyId[ReportedPrefix.Length..]
                : keyId;
            if (!bare.StartsWith("key/", StringComparison.Ordinal))
            {
                failure = "The key identifier does not start with 'key/'.";
                return false;
            }

            failure = null;
            return true;
        }

        public bool TryValidateIdentity(string identity, [NotNullWhen(false)] out string? failure)
        {
            if (!identity.StartsWith("id-", StringComparison.Ordinal))
            {
                failure = "The identity does not start with 'id-'.";
                return false;
            }

            failure = null;
            return true;
        }

        public bool TryGetLocation(string keyId, [NotNullWhen(true)] out string? location)
        {
            var parts = keyId.Split('/');
            location = parts.Length == 3 ? parts[1] : null;
            return location is not null;
        }

        public ValueTask<RemoteKeyWrapResult> WrapAsync(
            RemoteKeyWrapRequest request,
            ReadOnlyMemory<byte> key,
            IBufferWriter<byte> ciphertext,
            CancellationToken cancellationToken
        )
        {
            Requests.Add(request);
            if (Failure is not null)
                return ValueTask.FromException<RemoteKeyWrapResult>(Failure);

            ciphertext.Write(key.Span);
            ciphertext.Write(request.Context.Span);

            var result = new RemoteKeyWrapResult { KeyId = ReportedPrefix + request.KeyId };
            return ValueTask.FromResult(result);
        }

        public ValueTask UnwrapAsync(
            RemoteKeyWrapRequest request,
            ReadOnlyMemory<byte> ciphertext,
            IBufferWriter<byte> key,
            CancellationToken cancellationToken
        )
        {
            Requests.Add(request);
            if (Failure is not null)
                return ValueTask.FromException(Failure);

            var keyLength = ciphertext.Length - request.Context.Length;
            if (keyLength < 0 || !ciphertext.Span[keyLength..].SequenceEqual(request.Context.Span))
            {
                var contextFailure = new CryptographicException("The context does not match.");
                return ValueTask.FromException(contextFailure);
            }

            key.Write(ciphertext.Span[..keyLength]);
            return ValueTask.CompletedTask;
        }
    }
}
