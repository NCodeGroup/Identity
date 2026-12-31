// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Entities;

/// <summary>
/// Indicates that an entity is owned by a tenant or by no tenant, such as a dispatched job of a tenant or of the
/// platform, and stays outside the tenant-scoping global query filter, so a reader that serves every owner sees its
/// rows. Removing a tenant removes the rows that name it, exactly as it removes the rows of an
/// <see cref="ISupportTenantEntity"/>.
/// </summary>
// See ADR-1212 and ADR-1558.
[PublicAPI]
public interface ISupportOptionalTenantEntity
{
    /// <summary>
    /// Gets the identifier of the tenant that owns the entity, or <see langword="null"/> when no tenant owns it.
    /// </summary>
    string? TenantId { get; }
}
