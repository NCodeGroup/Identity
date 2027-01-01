// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;
using JetBrains.Annotations;
using NCode.Buffers;
using NCode.Identity.Secrets.Persistence;

namespace NCode.Identity.OpenId.Management.Contracts.Connections;

/// <summary>
/// Represents the request body to rotate a connection's credential: the server adds a replacement beside the rotated
/// credential, so both are stored while the provider accepts both. No response returns a value.
/// </summary>
// See ADR-1563.
[PublicAPI]
[ExcludeFromCodeCoverage]
public sealed class RotateConnectionSecretRequest
{
    /// <summary>
    /// Gets the replacement of a shared secret as the provider issued it, which rotating a shared secret requires, or
    /// <c>null</c> to rotate a key pair, whose replacement the server generates.
    /// </summary>
    [JsonConverter(typeof(RevealedSecretJsonConverter))]
    public Secret<char>? Value { get; init; }

    /// <summary>
    /// Gets the <see cref="DateTimeOffset"/> when the replacement expires and is no longer used.
    /// </summary>
    public required DateTimeOffset ExpiresWhen { get; init; }

    /// <summary>
    /// Gets the <see cref="DateTimeOffset"/> when the server starts to sign with the replacement of a key pair, which
    /// rotating a key pair requires, so its public half can be registered at the provider first; or <c>null</c> to
    /// rotate a shared secret, which is presented as soon as it is stored.
    /// </summary>
    public DateTimeOffset? ActivatesWhen { get; init; }

    /// <summary>
    /// Gets the <see cref="DateTimeOffset"/> when the rotated credential stops being used, or <see langword="null"/> to
    /// keep its current expiry. A value later than its current expiry is ignored, so rotation never extends the rotated
    /// credential.
    /// </summary>
    public DateTimeOffset? RotatedExpiresWhen { get; init; }
}
