// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using JetBrains.Annotations;
using NCode.Identity.OpenId.Connections;

namespace NCode.Identity.OpenId.PrincipalResolution;

/// <summary>
/// Contains an identity that a connection has just authenticated and that is not resolved to a principal yet, such as a
/// local account that verified its password or a user an upstream provider signed in. The connection and the subject
/// name it together, and the subject means nothing outside the connection: it is never read as the identifier of a
/// principal or as the principal of a client.
/// </summary>
// See ADR-1035 and ADR-1564.
[PublicAPI]
public sealed class ConnectionIdentity
{
    /// <summary>
    /// Gets the enabled connection that authenticated the identity, whose settings configure how it is linked. It comes
    /// from the path that authenticated the identity, never from a claim.
    /// </summary>
    public required ResolvedConnection Connection { get; init; }

    /// <summary>
    /// Gets the subject exactly as the connection issued it, such as the <c>sub</c> of an upstream provider or the
    /// identifier of a local account. It is a case-sensitive string.
    /// </summary>
    public required string Subject { get; init; }

    /// <summary>
    /// Gets the upstream issuer, recorded for audit and display when the identity is provisioned, or <c>null</c> when
    /// the connection has none. It is not part of any key.
    /// </summary>
    public required string? Issuer { get; init; }

    /// <summary>
    /// Gets the principal the server built for the identity, whose claims the linking policy reads. Its subject claim
    /// does not resolve the identity; <see cref="Subject"/> does.
    /// </summary>
    public required ClaimsPrincipal User { get; init; }
}
