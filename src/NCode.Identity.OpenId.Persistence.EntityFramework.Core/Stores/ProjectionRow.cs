// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Core.Stores;

/// <summary>
/// Contains a projection of an entity with the surrogate key that a page of projections continues from. The key stays
/// inside the store.
/// </summary>
/// <typeparam name="TProjection">The type of the projection.</typeparam>
// See ADR-1517.
[ExcludeFromCodeCoverage]
internal sealed class ProjectionRow<TProjection>
    where TProjection : class
{
    /// <summary>
    /// Gets the surrogate key of the entity.
    /// </summary>
    public required Guid Id { get; init; }

    /// <summary>
    /// Gets the projection of the entity.
    /// </summary>
    public required TProjection Projection { get; init; }
}
