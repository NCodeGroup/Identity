// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;
using JetBrains.Annotations;
using NCode.Buffers;
using NCode.Identity.Secrets.Persistence;

namespace NCode.Identity.OpenId.Management.Contracts.Connections;

/// <summary>
/// Represents the request body to store a shared secret that a connection's upstream provider issued, such as its
/// <c>client_secret</c>. No response returns the value.
/// </summary>
// See ADR-1563.
[PublicAPI]
[ExcludeFromCodeCoverage]
public sealed class CreateConnectionSharedSecretRequest
{
    /// <summary>
    /// Gets the shared secret as the provider issued it: 1 to 4096 printable ASCII characters. It is stored protected
    /// under the tenant's master key and is never returned, logged, traced or audited.
    /// </summary>
    [JsonConverter(typeof(RevealedSecretJsonConverter))]
    public required Secret<char> Value { get; init; }

    /// <summary>
    /// Gets the <see cref="DateTimeOffset"/> when the provider stops accepting the secret, which ends its use.
    /// </summary>
    public required DateTimeOffset ExpiresWhen { get; init; }
}
