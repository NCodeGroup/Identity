// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Describes a claim type whose value is always the server's own statement, so no connection's claim mapping can
/// produce it. A package that stamps a claim of its own contributes one through
/// <c>ICollectionDataSource&lt;ServerOwnedClaimType&gt;</c>, and every connection of an upstream provider respects it.
/// </summary>
// See ADR-1564 and ADR-1150.
[PublicAPI]
public sealed class ServerOwnedClaimType
{
    /// <summary>
    /// Gets the claim type, such as <c>iss</c>. It is recognized whatever its case, because a
    /// <see cref="System.Security.Claims.ClaimsPrincipal"/> finds its claims without regard to case.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// Gets a value indicating whether a local account may hold a claim of this type. The claims of a local account are
    /// the server's own record, so the type of a fact about the user that the account records, such as
    /// <c>phone_number_verified</c>, allows it. It is <see langword="false"/> by default, for a type that describes a
    /// token, a session or an authentication.
    /// </summary>
    public bool CanLocalAccountHold { get; init; }
}
