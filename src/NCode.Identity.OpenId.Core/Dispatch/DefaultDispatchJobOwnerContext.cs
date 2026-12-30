// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.Dispatch;
using NCode.Identity.OpenId.Persistence.Tenants;

namespace NCode.Identity.OpenId.Dispatch;

/// <summary>
/// Provides the default implementation of <see cref="IDispatchJobOwnerContext"/> that names the ambient tenant as the
/// owner of a dispatched job and runs a job under its tenant's ambient scope.
/// </summary>
/// <param name="ambientTenantAccessor">The accessor of the ambient tenant scope.</param>
// See ADR-1558.
internal sealed class DefaultDispatchJobOwnerContext(IAmbientTenantAccessor ambientTenantAccessor)
    : IDispatchJobOwnerContext
{
    /// <summary>
    /// Gets the accessor of the ambient tenant scope.
    /// </summary>
    private IAmbientTenantAccessor AmbientTenantAccessor { get; } = ambientTenantAccessor;

    /// <inheritdoc />
    public string? CurrentTenantId =>
        AmbientTenantAccessor.IsScoped ? AmbientTenantAccessor.TenantId : null;

    /// <inheritdoc />
    public IDisposable BeginScope(string? tenantId) =>
        tenantId is null ? PlatformJobScope.Instance : AmbientTenantAccessor.BeginScope(tenantId);
}
