// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Claims;
using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Contains the claims a connection's mapping read from what its provider asserted.
/// </summary>
// See ADR-1564.
[PublicAPI]
public sealed class MappedUpstreamClaims
{
    /// <summary>
    /// Gets the claims the mapping lists, under the claim types it gives them. A claim of a type the server owns can be
    /// among them, and <see cref="IUpstreamPrincipalFactory"/> drops it.
    /// </summary>
    public required ImmutableArray<Claim> Claims { get; init; }

    /// <summary>
    /// Gets a value indicating whether the mapped email address counts as verified: the mapping produced one address,
    /// its domain is one the connection trusts its provider for, and the provider asserted the address as verified, or
    /// asserted nothing about it and the mapping trusts that.
    /// </summary>
    public required bool IsEmailVerified { get; init; }
}
