// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using JetBrains.Annotations;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.OpenId.PrincipalResolution;

/// <summary>
/// Provides an abstraction that resolves an authenticated caller to a stable, server-owned principal identifier (the
/// value authority references and that is emitted as the <c>sub</c> claim).
/// </summary>
[PublicAPI]
public interface IPrincipalResolver
{
    /// <summary>
    /// Resolves the stable principal identifier for an already-provisioned caller, without provisioning. Used by
    /// read-only paths (such as authorization) where a caller that has never been seen simply has no authority.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> for the current request, whose tenant settings
    /// configure how the caller is resolved.</param>
    /// <param name="user">The authenticated caller.</param>
    /// <param name="storeManager">The <see cref="IStoreManager"/> whose unit of work the lookup participates
    /// in.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the resolved
    /// principal identifier, or <c>null</c> when the caller cannot be resolved to a provisioned principal.</returns>
    ValueTask<string?> ResolvePrincipalIdOrDefaultAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal user,
        IStoreManager storeManager,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Resolves the stable principal identifier for a caller, provisioning a principal (and its connection identity) on
    /// first sight. Used by write paths (such as recording resource ownership) that must attribute an action to a
    /// durable principal.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> for the current request, whose tenant settings
    /// configure how the caller is resolved.</param>
    /// <param name="user">The authenticated caller.</param>
    /// <param name="storeManager">The <see cref="IStoreManager"/> whose unit of work the provisioning participates
    /// in.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the resolved
    /// principal identifier.</returns>
    ValueTask<string> ResolvePrincipalIdAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal user,
        IStoreManager storeManager,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Resolves the stable principal identifier for a caller, provisioning a principal (and its connection identity) on
    /// first sight, managing its own store unit of work. This is the entry-point convenience used where an
    /// authentication is first established (interactive login, the resource-owner password grant, bearer re-auth) to
    /// obtain the single server-owned subject every downstream grant, session, and token references. Falls back to the
    /// raw extracted subject when the caller has no resolvable upstream identity.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> for the current request, whose tenant settings
    /// configure how the caller is resolved.</param>
    /// <param name="user">The authenticated caller.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the resolved
    /// principal identifier.</returns>
    ValueTask<string> ResolvePrincipalIdAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal user,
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
