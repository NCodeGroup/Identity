// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;
using NCode.Identity.OpenId.Persistence.Tenants;

namespace NCode.Identity.OpenId.Contexts;

/// <summary>
/// The shared endpoint filter that opens the ambient tenant scope, which tenant-scoped data access reads, of the
/// <see cref="OpenIdContext"/> the <see cref="OpenIdEnvironmentGate"/> published on the request, for as long as the
/// endpoint runs. An endpoint group installs the gate and this filter together, so the gates after the environment gate
/// see the context and the endpoint runs inside its tenant's scope.
/// </summary>
/// <param name="ambientTenantAccessor">The accessor of the ambient tenant scope.</param>
// See ADR-1018 and ADR-1036.
[PublicAPI]
public sealed class OpenIdEnvironmentEndpointFilter(IAmbientTenantAccessor ambientTenantAccessor)
    : IEndpointFilter
{
    /// <summary>
    /// Gets the accessor of the ambient tenant scope.
    /// </summary>
    private IAmbientTenantAccessor AmbientTenantAccessor { get; } = ambientTenantAccessor;

    /// <inheritdoc />
    public async ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next
    )
    {
        // The environment gate publishes the context; without it the request never entered the OpenID pipeline.
        var feature = context.HttpContext.Features.Get<IOpenIdContextFeature>();
        if (feature is null)
            return await next(context);

        using var scope = AmbientTenantAccessor.BeginScope(feature.OpenIdContext.Tenant.TenantId);
        return await next(context);
    }
}
