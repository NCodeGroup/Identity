// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Authentication.Persistence;

/// <summary>
/// Contains the identifiers of a persisted grant.
/// </summary>
[PublicAPI]
public readonly record struct PersistedGrantId
{
    /// <summary>
    /// Gets the tenant identifier that scopes the grant.
    /// </summary>
    public required string TenantId { get; init; }

    /// <summary>
    /// Gets the type of the grant.
    /// </summary>
    public required string GrantType { get; init; }

    /// <summary>
    /// Gets the Base64 SHA-256 hash of the tenant identifier and the grant's key, which keys the grant in storage. The
    /// grant's key itself is never held here or stored.
    /// </summary>
    public required string HashedKey { get; init; }
}
