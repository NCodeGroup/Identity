// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.Dispatch;

/// <summary>
/// Provides the owner of a dispatched job and runs a job under its owner.
/// </summary>
// See ADR-1558.
[PublicAPI]
public interface IDispatchJobOwnerContext
{
    /// <summary>
    /// Gets the identifier of the tenant that owns a job dispatched now, or <see langword="null"/> for the platform.
    /// </summary>
    string? CurrentTenantId { get; }

    /// <summary>
    /// Begins the scope in which a job runs under its owner.
    /// </summary>
    /// <param name="tenantId">The identifier of the tenant that owns the job, or <see langword="null"/> for the
    /// platform.</param>
    /// <returns>The <see cref="IDisposable"/> that ends the scope.</returns>
    IDisposable BeginScope(string? tenantId);
}
