// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NCode.Buffers;
using NCode.Identity.Secrets.KeyWrapping;
using NCode.Identity.Secrets.Options;
using NCode.Identity.Secrets.Persistence.Options;
using NCode.Secrets.RemoteKeys;

namespace NCode.Identity.Secrets.Persistence.Protection;

/// <summary>
/// Provides the one implementation of <see cref="IReferencedKeyWrapper"/> over a key management service: it wraps and
/// unwraps through the service's <see cref="IRemoteKeyWrapper"/>, under the root key that
/// <see cref="SecretProtectionOptions.RootKeyId"/> names or under the key an owner names, and names no vendor.
/// </summary>
/// <remarks>
/// <para>
/// Both paths build their request in one method, so they cannot differ. The context goes to the service under the label
/// <see cref="ContextLabel"/>, an access carries the session name <see cref="SessionName"/>, and the wrapped bytes are
/// stored as unpadded base64url text with the identifier the service reported, which unwraps them without any
/// configuration.
/// </para>
/// <para>
/// A key, configured or named, is refused when the location it names is not one of
/// <see cref="KeyResidencyOptions.CloudRegions"/>. A key whose identifier names no location cannot be checked and is
/// allowed, and so is every key when the deployment names no region. A wrapped key is unwrapped under the key it
/// recorded without a residency check, so a master key wrapped before the regions changed stays readable.
/// </para>
/// <para>
/// The service's failures propagate unchanged: a ciphertext or context it rejects is a
/// <see cref="CryptographicException"/>, a response that fails an integrity check an <see cref="IOException"/>, and an
/// outage is never read as a wrong key.
/// </para>
/// </remarks>
/// <param name="wrapper">The key management service's wrap contract.</param>
/// <param name="protectionOptions">The options that name the root key.</param>
/// <param name="residencyOptions">The options that name the cloud regions of the deployment's keys.</param>
// See ADR-1260 and ADR-1542.
internal sealed class RemoteKeyWrapperAdapter(
    IRemoteKeyWrapper wrapper,
    IOptions<SecretProtectionOptions> protectionOptions,
    IOptions<KeyResidencyOptions> residencyOptions
) : IReferencedKeyWrapper
{
    /// <summary>
    /// The label that the context of a wrapped key is passed under, which AWS KMS records as the key of its encryption
    /// context entry, so an IAM policy can require it.
    /// </summary>
    internal const string ContextLabel = "ncode-identity:root-context";

    /// <summary>
    /// The session name that the holder of a key sees in its audit log when the adapter reaches the key through an
    /// identity the holder grants.
    /// </summary>
    internal const string SessionName = "ncode-identity-root-key";

    /// <summary>
    /// The configuration key that names the root key, as the failures that refuse it name it.
    /// </summary>
    private const string RootKeyIdKey =
        $"{SecretProtectionOptions.DefaultSectionName}:{nameof(SecretProtectionOptions.RootKeyId)}";

    /// <summary>
    /// Gets the key management service's wrap contract, which every wrap and unwrap goes through.
    /// </summary>
    private IRemoteKeyWrapper Wrapper { get; } = wrapper;

    /// <summary>
    /// Gets the options that name the root key.
    /// </summary>
    private IOptions<SecretProtectionOptions> ProtectionOptions { get; } = protectionOptions;

    /// <summary>
    /// Gets the options that name the cloud regions of the deployment's keys.
    /// </summary>
    private IOptions<KeyResidencyOptions> ResidencyOptions { get; } = residencyOptions;

    /// <inheritdoc />
    public string Name => Wrapper.Name;

    /// <summary>
    /// Creates one adapter for each key management service whose <see cref="IRemoteKeyWrapper"/> the
    /// <see cref="IRemoteKeyServiceCatalog"/> holds, in the order of the catalog's names.
    /// </summary>
    /// <param name="serviceProvider">The services that hold the catalog and the options.</param>
    /// <returns>The adapters; empty when no catalog is registered.</returns>
    public static IEnumerable<IKeyWrapper> CreateAll(IServiceProvider serviceProvider)
    {
        ArgumentNullException.ThrowIfNull(serviceProvider);

        var catalog = serviceProvider.GetService<IRemoteKeyServiceCatalog>();
        if (catalog is null)
            return [];

        var protectionOptions = serviceProvider.GetRequiredService<
            IOptions<SecretProtectionOptions>
        >();
        var residencyOptions = serviceProvider.GetRequiredService<IOptions<KeyResidencyOptions>>();

        var adapters = new List<IKeyWrapper>();
        foreach (var name in catalog.Names.Order(StringComparer.Ordinal))
        {
            if (!catalog.TryGet<IRemoteKeyWrapper>(name, out var wrapper))
                continue;

            var adapter = new RemoteKeyWrapperAdapter(wrapper, protectionOptions, residencyOptions);
            adapters.Add(adapter);
        }

        return adapters;
    }

    /// <inheritdoc />
    public IReadOnlyList<string> GetConfigurationFailures()
    {
        var rootKeyId = ProtectionOptions.Value.RootKeyId;
        if (string.IsNullOrWhiteSpace(rootKeyId))
        {
            return
            [
                $"{RootKeyIdKey} is required when the root key provider is the key management service '{Name}'. "
                    + "Name the root key in the form that service uses.",
            ];
        }

        return TryValidateKeyReference(rootKeyId, out var failure)
            ? []
            : [$"{RootKeyIdKey} {failure}."];
    }

    /// <inheritdoc />
    public IReadOnlyList<string> GetReferenceConfigurationFailures() => [];

    /// <inheritdoc />
    public bool TryValidateKeyReference(
        string keyReference,
        [NotNullWhen(false)] out string? failure
    )
    {
        if (!Wrapper.TryValidateKeyId(keyReference, out var keyIdFailure))
        {
            failure = $"is not a key that '{Name}' accepts: {keyIdFailure.TrimEnd('.')}";
            return false;
        }

        if (
            ResidencyOptions.Value.CloudRegions is { Count: > 0 } cloudRegions
            && Wrapper.TryGetLocation(keyReference, out var location)
            && !cloudRegions.Contains(location, StringComparer.Ordinal)
        )
        {
            failure =
                $"names a key in '{location}', which is not one of the deployment's cloud regions: "
                + string.Join(", ", cloudRegions);
            return false;
        }

        failure = null;
        return true;
    }

    /// <inheritdoc />
    public bool TryValidateAccessIdentity(
        string accessIdentity,
        [NotNullWhen(false)] out string? failure
    )
    {
        if (Wrapper.TryValidateIdentity(accessIdentity, out var identityFailure))
        {
            failure = null;
            return true;
        }

        failure = $"is not an identity that '{Name}' accepts: {identityFailure.TrimEnd('.')}";
        return false;
    }

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">
    /// Thrown when <see cref="SecretProtectionOptions.RootKeyId"/> is not set or fails
    /// <see cref="TryValidateKeyReference"/>.
    /// </exception>
    public ValueTask<WrappedKey> WrapAsync(
        ReadOnlyMemory<byte> key,
        ReadOnlyMemory<byte> context,
        CancellationToken cancellationToken
    )
    {
        var failures = GetConfigurationFailures();
        var rootKeyId = ProtectionOptions.Value.RootKeyId;
        if (failures.Count > 0 || rootKeyId is null)
        {
            var message = string.Join(" ", failures);
            throw new InvalidOperationException(message);
        }

        return WrapUnderAsync(rootKeyId, access: null, key, context, cancellationToken);
    }

    /// <inheritdoc />
    public ValueTask<WrappedKey> WrapAsync(
        ReferencedKey referencedKey,
        ReadOnlyMemory<byte> key,
        ReadOnlyMemory<byte> context,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(referencedKey);

        if (!TryValidateKeyReference(referencedKey.KeyReference, out var failure))
            throw new ArgumentException($"The key reference {failure}.", nameof(referencedKey));

        if (
            referencedKey.Access is { } access
            && !TryValidateAccessIdentity(access.Identity, out var accessFailure)
        )
        {
            throw new ArgumentException(
                $"The access identity {accessFailure}.",
                nameof(referencedKey)
            );
        }

        return WrapUnderAsync(
            referencedKey.KeyReference,
            referencedKey.Access,
            key,
            context,
            cancellationToken
        );
    }

    /// <inheritdoc />
    public ValueTask UnwrapAsync(
        WrappedKey wrappedKey,
        ReadOnlyMemory<byte> context,
        IBufferWriter<byte> destination,
        CancellationToken cancellationToken
    ) => UnwrapUnderAsync(wrappedKey, access: null, context, destination, cancellationToken);

    /// <inheritdoc />
    public ValueTask UnwrapAsync(
        WrappedKey wrappedKey,
        KeyAccess access,
        ReadOnlyMemory<byte> context,
        IBufferWriter<byte> destination,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(access);

        return UnwrapUnderAsync(wrappedKey, access, context, destination, cancellationToken);
    }

    /// <summary>
    /// Builds the request of a wrap or an unwrap. It is the one place a request is built, so the root and an owner's
    /// key are wrapped and unwrapped alike.
    /// </summary>
    /// <param name="keyId">The identifier of the key to wrap or unwrap under.</param>
    /// <param name="access">The identity through which the key is reached, or <see langword="null"/> to reach it as the
    /// deployment.</param>
    /// <param name="context">The context bound to the wrapped key.</param>
    /// <returns>The request, which carries the context under <see cref="ContextLabel"/> and an access under the session
    /// name <see cref="SessionName"/>.</returns>
    private static RemoteKeyWrapRequest CreateRequest(
        string keyId,
        KeyAccess? access,
        ReadOnlyMemory<byte> context
    ) =>
        new()
        {
            KeyId = keyId,
            Access = access is null
                ? null
                : new RemoteKeyAccess
                {
                    Identity = access.Identity,
                    Binding = access.Binding,
                    SessionName = SessionName,
                },
            Label = ContextLabel,
            Context = context,
        };

    /// <summary>
    /// Wraps a key under the key that <paramref name="keyId"/> names, which the caller has already checked.
    /// </summary>
    /// <param name="keyId">The identifier of the key to wrap under.</param>
    /// <param name="access">The identity through which the key is reached, or <see langword="null"/> to reach it as the
    /// deployment.</param>
    /// <param name="key">The key to wrap.</param>
    /// <param name="context">The context bound to the wrapped key.</param>
    /// <param name="cancellationToken">The token that cancels the call to the service.</param>
    /// <returns>The wrapped key, which names the key the service reported and holds the ciphertext as unpadded
    /// base64url text.</returns>
    private async ValueTask<WrappedKey> WrapUnderAsync(
        string keyId,
        KeyAccess? access,
        ReadOnlyMemory<byte> key,
        ReadOnlyMemory<byte> context,
        CancellationToken cancellationToken
    )
    {
        var request = CreateRequest(keyId, access, context);

        using var ciphertext = BufferFactory.CreateContiguousBufferWriter(isSensitive: false);
        var result = await Wrapper.WrapAsync(request, key, ciphertext, cancellationToken);

        return new WrappedKey
        {
            WrapperName = Name,
            KeyId = result.KeyId,
            Ciphertext = BinaryTextEncoding.EncodeToString(
                ciphertext.WrittenSpan,
                BinaryTextFormat.Base64UrlStrict
            ),
        };
    }

    /// <summary>
    /// Unwraps a key under the key it recorded. A stored key that names no key of this service is a wrong key, as a
    /// ciphertext the service rejects is, so it is refused before the service is called.
    /// </summary>
    /// <param name="wrappedKey">The wrapped key, which names the key it was wrapped under.</param>
    /// <param name="access">The identity through which the key is reached, or <see langword="null"/> to reach it as the
    /// deployment.</param>
    /// <param name="context">The context bound to the wrapped key.</param>
    /// <param name="destination">The writer that receives the unwrapped key.</param>
    /// <param name="cancellationToken">The token that cancels the call to the service.</param>
    /// <returns>A task that completes once the key is written to <paramref name="destination"/>.</returns>
    /// <exception cref="CryptographicException">
    /// Thrown when the wrapped key names a key this service does not accept.
    /// </exception>
    private async ValueTask UnwrapUnderAsync(
        WrappedKey wrappedKey,
        KeyAccess? access,
        ReadOnlyMemory<byte> context,
        IBufferWriter<byte> destination,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(wrappedKey);
        ArgumentNullException.ThrowIfNull(destination);

        if (!Wrapper.TryValidateKeyId(wrappedKey.KeyId, out var failure))
        {
            throw new CryptographicException(
                $"The wrapped key names a key that '{Name}' does not accept: {failure}"
            );
        }

        var request = CreateRequest(wrappedKey.KeyId, access, context);

        using var lease = WrappedKeyCiphertext.Rent(wrappedKey.Ciphertext, out var ciphertext);
        await Wrapper.UnwrapAsync(request, ciphertext, destination, cancellationToken);
    }
}
