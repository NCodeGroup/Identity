// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Tenants.Keys;

/// <summary>
/// Rotates a key of a tenant on demand: a successor like the key is generated to take over at the instant the operator
/// chooses and to retire when the operator chooses, and the rotated key stops signing or encrypting at the hand-over.
/// </summary>
// See ADR-1556.
[PublicAPI]
public interface ITenantKeyRotator
{
    /// <summary>
    /// Rotates the tenant's key that the request names, in one unit of work.
    /// </summary>
    /// <param name="request">The rotation to make.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the
    /// outcome.</returns>
    ValueTask<TenantKeyRotationResult> RotateAsync(
        TenantKeyRotationRequest request,
        CancellationToken cancellationToken
    );
}
