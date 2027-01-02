// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using NCode.Identity.OpenId.Contexts;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// The <see cref="IInteractiveSecondFactorManager"/> of a surface whose backend stores no second-factor credential: it
/// always reports that none are supported, so the surface offers no security page until a backend that stores them
/// replaces it.
/// </summary>
internal sealed class DefaultInteractiveSecondFactorManager : IInteractiveSecondFactorManager
{
    /// <inheritdoc />
    public ValueTask<bool> CanHoldAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken
    ) => ValueTask.FromResult(false);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<InteractiveSecondFactorCredential>?> ListOrDefaultAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken
    ) => ValueTask.FromResult<IReadOnlyList<InteractiveSecondFactorCredential>?>(null);

    /// <inheritdoc />
    public ValueTask<bool> RemoveAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal principal,
        string credentialId,
        InteractiveLocale locale,
        CancellationToken cancellationToken
    ) => ValueTask.FromResult(false);

    /// <inheritdoc />
    public ValueTask<bool> RenameAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal principal,
        string credentialId,
        string name,
        CancellationToken cancellationToken
    ) => ValueTask.FromResult(false);
}
