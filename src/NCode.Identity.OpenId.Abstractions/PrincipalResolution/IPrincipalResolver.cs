// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using JetBrains.Annotations;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.OpenId.PrincipalResolution;

/// <summary>
/// Provides an abstraction that resolves who a request acts for to a stable, server-owned principal identifier (the
/// value authority references and that is emitted as the <c>sub</c> claim). It takes two inputs that never mix: a
/// caller whose subject the server issued, which it only looks up, and an identity a connection has just authenticated,
/// which it finds by the connection and the subject alone and provisions on first sight.
/// </summary>
// See ADR-1035.
[PublicAPI]
public interface IPrincipalResolver
{
    /// <summary>
    /// Resolves the stable principal identifier for a caller whose subject the server issued, such as the subject of a
    /// session or of a token of the tenant, without provisioning. The subject is the identifier of a principal or the
    /// principal of a client acting for itself. The subject of an identity that a connection authenticated never goes
    /// here: a connection can choose any subject, the identifier of another principal included.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> for the current request, whose tenant settings
    /// configure how the caller is resolved.</param>
    /// <param name="user">The caller, authenticated by a session or a token the server issued.</param>
    /// <param name="storeManager">The <see cref="IStoreManager"/> whose unit of work the lookup participates
    /// in.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the resolved
    /// principal identifier, or <c>null</c> when the subject names no principal or names a disabled client.</returns>
    ValueTask<string?> ResolvePrincipalIdOrDefaultAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal user,
        IStoreManager storeManager,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Resolves the stable principal identifier for an identity a connection has just authenticated, provisioning a
    /// principal (and its connection identity) on first sight. The identity is found by its connection and its subject
    /// and by nothing else, so a subject that equals the identifier of another principal, or of a client, reaches
    /// neither. Every path that authenticates an identity resolves it here, before it creates a session or issues a
    /// token. The method manages its own store unit of work.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> for the current request, whose tenant owns the
    /// identity.</param>
    /// <param name="identity">The <see cref="ConnectionIdentity"/> to resolve, whose connection is enabled.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the resolved
    /// principal identifier.</returns>
    /// <exception cref="ArgumentException">The identity has no subject.</exception>
    /// <exception cref="InvalidOperationException">The connection of the identity is disabled.</exception>
    ValueTask<string> ResolvePrincipalIdAsync(
        OpenIdContext openIdContext,
        ConnectionIdentity identity,
        CancellationToken cancellationToken
    );
}
