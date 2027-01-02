// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using JetBrains.Annotations;
using NCode.Identity.OpenId.Contexts;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// Lists and removes the second-factor credentials of the end user who is signed in to the interactive surface, and
/// tells whether their account can hold any. A backend that stores credentials replaces the default, which reports that
/// none are supported, so the surface offers no security page. The surface asks for a recent proof of the end user
/// before it calls <see cref="RemoveAsync"/>.
/// </summary>
// See ADR-1566.
[PublicAPI]
public interface IInteractiveSecondFactorManager
{
    /// <summary>
    /// Determines whether the signed-in end user has an account that can hold second-factor credentials. It reads no
    /// credential, so its cost doesn't grow with the number the account holds.
    /// </summary>
    /// <param name="openIdContext">The resolved <see cref="OpenIdContext"/> whose tenant scopes the account
    /// lookup.</param>
    /// <param name="principal">The <see cref="ClaimsPrincipal"/> of the signed-in end user.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns><see langword="true"/> when the account can hold credentials, whether or not it holds one.</returns>
    ValueTask<bool> CanHoldAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Lists the credentials of the signed-in end user, in the order they were enrolled.
    /// </summary>
    /// <param name="openIdContext">The resolved <see cref="OpenIdContext"/> whose tenant scopes the account
    /// lookup.</param>
    /// <param name="principal">The <see cref="ClaimsPrincipal"/> of the signed-in end user.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>The credentials, or <see langword="null"/> when the end user has no account that can hold any, for
    /// which <see cref="CanHoldAsync"/> returns <see langword="false"/>.</returns>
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

    /// <summary>
    /// Renames a credential of the signed-in end user. It ends no session. The surface asks for a recent proof of the
    /// end user before it calls this method, and trims the name.
    /// </summary>
    /// <param name="openIdContext">The resolved <see cref="OpenIdContext"/> whose tenant scopes the account
    /// lookup.</param>
    /// <param name="principal">The <see cref="ClaimsPrincipal"/> of the signed-in end user.</param>
    /// <param name="credentialId">The identifier of the credential.</param>
    /// <param name="name">The new name of the credential.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns><see langword="true"/> when the credential is renamed, or <see langword="false"/> when the end user
    /// holds no such credential.</returns>
    ValueTask<bool> RenameAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal principal,
        string credentialId,
        string name,
        CancellationToken cancellationToken
    );
}
