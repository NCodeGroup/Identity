// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;
using NCode.Identity.Persistence;
using NCode.Secrets;

namespace NCode.Identity.Secrets.Persistence.DataContracts;

/// <summary>
/// Contains a read projection of a secret for a reader that shows the secret's metadata. It has no member for the
/// secret's stored value or its public half, so its query returns neither.
/// </summary>
// See ADR-1050 and ADR-1080.
[PublicAPI]
[ExcludeFromCodeCoverage]
public sealed class SecretMetadataProjection : ISupportSecretId, ISupportConcurrencyToken
{
    /// <inheritdoc/>
    [MaxLength(MaxLengths.ResourceId)]
    public required string SecretId { get; init; }

    /// <summary>
    /// Gets the key identifier (<c>kid</c>) the key is selected by, or <c>null</c> when the key is identified by its
    /// <see cref="SecretId"/>.
    /// </summary>
    [MaxLength(SecretMaxLengths.KeyId)]
    public required string? KeyId { get; init; }

    /// <inheritdoc/>
    [MaxLength(MaxLengths.ConcurrencyToken)]
    public required string ConcurrencyToken { get; init; }

    /// <summary>
    /// Gets the intended use for the secret, or <c>null</c> for any use. See <see cref="SecretKeyUses"/> for possible
    /// values.
    /// </summary>
    [MaxLength(SecretMaxLengths.Use)]
    public required string? Use { get; init; }

    /// <summary>
    /// Gets the intended algorithm for the secret, or <c>null</c> for any compatible algorithm.
    /// </summary>
    [MaxLength(SecretMaxLengths.Algorithm)]
    public required string? Algorithm { get; init; }

    /// <summary>
    /// Gets when the secret was created.
    /// </summary>
    public required DateTimeOffset CreatedWhen { get; init; }

    /// <summary>
    /// Gets when the secret's active window opens.
    /// </summary>
    public required DateTimeOffset ActivatesWhen { get; init; }

    /// <summary>
    /// Gets when the secret's active window closes.
    /// </summary>
    public required DateTimeOffset RetiresWhen { get; init; }

    /// <summary>
    /// Gets when the secret expires.
    /// </summary>
    public required DateTimeOffset ExpiresWhen { get; init; }

    /// <summary>
    /// Gets the type of the secret. See <see cref="SecretTypes"/> for possible values.
    /// </summary>
    [MaxLength(SecretMaxLengths.SecretType)]
    public required string SecretType { get; init; }

    /// <summary>
    /// Gets how the secret's value is encoded. See <see cref="SecretEncodings"/> for possible values.
    /// </summary>
    [MaxLength(SecretMaxLengths.SecretEncoding)]
    public required string SecretEncoding { get; init; }

    /// <summary>
    /// Gets the name of the component that manages the secret's lifecycle on its own, or <c>null</c> when the secret
    /// keeps the lifecycle its creator gave it.
    /// </summary>
    [MaxLength(SecretMaxLengths.ManagedBy)]
    public required string? ManagedBy { get; init; }

    /// <summary>
    /// Gets the size, in bits, of the key material.
    /// </summary>
    public required int KeySizeBits { get; init; }

    /// <summary>
    /// Gets the name of the remote key provider whose key management service holds the key, or <c>null</c> when the
    /// secret is not a remote key. The service's own identifier for the key has no member, because it names the
    /// deployment's infrastructure.
    /// </summary>
    public required string? RemoteKeyProvider { get; init; }
}
