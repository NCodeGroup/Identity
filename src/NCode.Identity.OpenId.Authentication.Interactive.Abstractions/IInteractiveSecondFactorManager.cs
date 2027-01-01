// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using JetBrains.Annotations;
using NCode.Identity.OpenId.Contexts;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// Lists and removes the second-factor credentials of the end user who is signed in to the interactive surface. A
/// backend that stores credentials replaces the default, which reports that none are supported, so the surface offers
/// no security page. The surface asks for a recent proof of the end user before it calls <see cref="RemoveAsync"/>.
/// </summary>
// See ADR-1566.
[PublicAPI]
public interface IInteractiveSecondFactorManager
{
    /// <summary>
    /// Lists the credentials of the signed-in end user, in the order they were enrolled.
    /// </summary>
    /// <param name="openIdContext">The resolved <see cref="OpenIdContext"/> whose tenant scopes the account
    /// lookup.</param>
    /// <param name="principal">The <see cref="ClaimsPrincipal"/> of the signed-in end user.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>The credentials, or <see langword="null"/> when the end user has no account that can hold
    /// any.</returns>
    ValueTask<IReadOnlyList<InteractiveSecondFactorCredential>?> ListOrDefaultAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Removes a credential of the signed-in end user.
    /// </summary>
    /// <param name="openIdContext">The resolved <see cref="OpenIdContext"/> whose tenant scopes the account
    /// lookup.</param>
    /// <param name="principal">The <see cref="ClaimsPrincipal"/> of the signed-in end user.</param>
    /// <param name="credentialId">The identifier of the credential.</param>
    /// <param name="locale">The <see cref="InteractiveLocale"/> whose messages word anything the backend sends.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns><see langword="true"/> when the credential is removed, or <see langword="false"/> when the end user
    /// holds no such credential.</returns>
    ValueTask<bool> RemoveAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal principal,
        string credentialId,
        InteractiveLocale locale,
        CancellationToken cancellationToken
    );
}
