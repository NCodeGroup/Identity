// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using NCode.Identity.RateLimiting;

namespace NCode.Identity.OpenId.Authentication.RateLimiting;

/// <summary>
/// Provides the registered <see cref="TenantRateLimit"/> instances by the name of the descriptor whose limit they set.
/// </summary>
// See ADR-1246.
internal interface ITenantRateLimitCatalog
{
    /// <summary>
    /// Gets the tenant limit of a descriptor.
    /// </summary>
    /// <param name="name">The <see cref="RateLimitDescriptor.Name"/> of the descriptor.</param>
    /// <param name="tenantRateLimit">The <see cref="TenantRateLimit"/> of the descriptor, when one is
    /// registered.</param>
    /// <returns><see langword="true"/> when a tenant limit is registered for the descriptor; otherwise,
    /// <see langword="false"/>.</returns>
    bool TryGet(string name, [NotNullWhen(true)] out TenantRateLimit? tenantRateLimit);
}
