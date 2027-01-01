// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using JetBrains.Annotations;
using NCode.Identity.OpenId.Contexts;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Turns what an upstream provider asserted into the principal of the user. Every path that authenticates an upstream
/// identity builds its principal here, so no strategy can stamp a claim the server owns.
/// </summary>
/// <remarks>
/// A replacement maps the claims with <see cref="IConnectionClaimMapper"/> and drops every claim type that
/// <see cref="IServerOwnedClaimTypeCatalog"/> says the server owns.
/// </remarks>
// See ADR-1564.
[PublicAPI]
public interface IUpstreamPrincipalFactory
{
    /// <summary>
    /// Creates the principal of an upstream identity. It carries the upstream subject under the tenant's first subject
    /// claim type, the connection, the tenant and the authentication as the server's own claims, and the claims the
    /// connection's mapping lists.
    /// </summary>
    /// <param name="openIdContext">The context of the request, whose tenant owns the connection.</param>
    /// <param name="connection">The connection whose provider authenticated the user.</param>
    /// <param name="upstreamIdentity">What the provider asserted.</param>
    /// <param name="authenticationType">The authentication type of the principal's identity.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask{TResult}"/> that represents the asynchronous operation, containing the
    /// principal.</returns>
    /// <exception cref="ArgumentException">The identity has no subject.</exception>
    ValueTask<ClaimsPrincipal> CreateAsync(
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        UpstreamIdentity upstreamIdentity,
        string authenticationType,
        CancellationToken cancellationToken
    );
}
