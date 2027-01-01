// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using NCode.Buffers;
using NCode.Identity.OpenId.Contexts;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// The <see cref="IInteractivePasswordConfirmer"/> of a surface whose backend holds no password: it confirms none, so
/// no change that needs a recent proof is made until a backend that holds passwords replaces it.
/// </summary>
internal sealed class DefaultInteractivePasswordConfirmer : IInteractivePasswordConfirmer
{
    /// <inheritdoc />
    public ValueTask<bool> ConfirmPasswordAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal principal,
        Secret<char> password,
        CancellationToken cancellationToken
    ) => ValueTask.FromResult(false);
}
