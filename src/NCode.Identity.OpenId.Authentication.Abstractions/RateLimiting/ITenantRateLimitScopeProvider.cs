// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.RateLimiting;

namespace NCode.Identity.OpenId.Authentication.RateLimiting;

/// <summary>
/// Provides the tenant scope, the <see cref="RateLimitScope"/> of a request to a surface that serves a tenant: its
/// counters lie in the tenant's keyspace, a limit is read from the tenant's settings and an unset limit is unlimited, a
/// judgement is counted in the rate-limiting metric with the tenant's environment type, and a refusal is logged with
/// the tenant's identifier. A surface that serves a tenant, such as the interactive sign-in and consent surface, gives
/// it as the scope of each request it judges once the request's tenant is resolved.
/// </summary>
// See ADR-1246.
[PublicAPI]
public interface ITenantRateLimitScopeProvider
{
    /// <summary>
    /// Gets the tenant scope of a request.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> of the request, whose tenant the scope counts
    /// in.</param>
    /// <returns>The tenant scope of the request.</returns>
    RateLimitScope GetScope(OpenIdContext openIdContext);
}
