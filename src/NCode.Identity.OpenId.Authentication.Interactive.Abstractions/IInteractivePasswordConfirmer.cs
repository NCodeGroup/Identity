// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using JetBrains.Annotations;
using NCode.Buffers;
using NCode.Identity.OpenId.Contexts;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// Verifies the password of the end user who is signed in to the interactive surface, before a change that needs a
/// recent proof of them. A backend that holds passwords replaces the default, which confirms none.
/// </summary>
// See ADR-1566.
[PublicAPI]
public interface IInteractivePasswordConfirmer
{
    /// <summary>
    /// Verifies the password of the signed-in end user under the limit on failed password attempts.
    /// </summary>
    /// <param name="openIdContext">The resolved <see cref="OpenIdContext"/> whose tenant scopes the credential
    /// lookup.</param>
    /// <param name="principal">The <see cref="ClaimsPrincipal"/> of the signed-in end user.</param>
    /// <param name="password">The password the end user presents. The caller owns and disposes it.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns><see langword="true"/> when the password is the end user's; <see langword="false"/> when it is wrong,
    /// the limit refuses it or the end user has no password.</returns>
    ValueTask<bool> ConfirmPasswordAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal principal,
        Secret<char> password,
        CancellationToken cancellationToken
    );
}
