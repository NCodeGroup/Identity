// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Identity.OpenId.Connections;

namespace NCode.Identity.OpenId.Authentication.Connections;

/// <summary>
/// Contains the connections an interactive sign-in offers and the one it preselects.
/// </summary>
// See ADR-1535.
[PublicAPI]
public sealed class SignInConnections
{
    /// <summary>
    /// Gets the connections the sign-in offers, ordered by name.
    /// </summary>
    public required IReadOnlyList<ResolvedConnection> Offered { get; init; }

    /// <summary>
    /// Gets the offered connection that the sign-in preselects, or <see langword="null"/> when none is preselected.
    /// </summary>
    public ResolvedConnection? Preselected { get; init; }

    /// <summary>
    /// Gets the client's allowed connections whose sign-in method is <see cref="ConnectionSignInMethods.Redirect"/>,
    /// ordered by name and narrowed to the requested one when the parked request names a connection.
    /// </summary>
    public IReadOnlyList<ResolvedConnection> Redirect { get; init; } = [];

    /// <summary>
    /// Gets the redirect connection the parked request names with <c>connection</c> or <c>idp:&lt;name&gt;</c>, or
    /// <see langword="null"/> when it names none or the named connection is not allowed.
    /// </summary>
    public ResolvedConnection? RequestedRedirect { get; init; }

    /// <summary>
    /// Gets a value indicating whether the parked request asks for a fresh authentication with <c>prompt=login</c>.
    /// </summary>
    public bool ForceAuthentication { get; init; }

    /// <summary>
    /// Gets the maximum authentication age of the parked request, or <see langword="null"/> when it has none.
    /// </summary>
    public TimeSpan? MaxAge { get; init; }
}
