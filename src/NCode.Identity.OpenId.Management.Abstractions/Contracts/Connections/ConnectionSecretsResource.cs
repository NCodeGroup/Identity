// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;
using NCode.Identity.OpenId.Management.Contracts.Secrets;
using NCode.Identity.OpenId.Persistence;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.Persistence;

namespace NCode.Identity.OpenId.Management.Contracts.Connections;

/// <summary>
/// Represents the REST resource for a <see cref="PersistedConnectionSecrets"/> instance: the metadata of the
/// credentials a connection holds, never a value.
/// </summary>
[PublicAPI]
[ExcludeFromCodeCoverage]
public sealed class ConnectionSecretsResource
    : ISupportConnectionId,
        ISupportTenantId,
        ISupportConcurrencyToken
{
    /// <inheritdoc cref="ISupportTenantId.TenantId"/>
    public required string TenantId { get; init; }

    /// <inheritdoc cref="ISupportConnectionId.ConnectionId"/>
    public required string ConnectionId { get; init; }

    /// <inheritdoc cref="ISupportConcurrencyToken.ConcurrencyToken"/>
    public required string ConcurrencyToken { get; init; }

    /// <summary>
    /// Gets the collection of secrets owned by this connection.
    /// </summary>
    public required IReadOnlyCollection<SecretResource> Secrets { get; init; }
}
