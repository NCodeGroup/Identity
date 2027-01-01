// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Configuration;

/// <summary>
/// Provides an <see cref="IModelCacheKeyFactory"/> that keys the cached model of an <see cref="OpenIdDbContext"/> by
/// the types of its model contributors too. Entity Framework caches a model by the type of its context for every
/// service provider of the process, so without them a host would get the model of whichever host built one first, with
/// the entities of that host's slices.
/// </summary>
// See ADR-1052.
internal sealed class OpenIdModelCacheKeyFactory : IModelCacheKeyFactory
{
    /// <inheritdoc />
    public object Create(DbContext context, bool designTime)
    {
        return context is OpenIdDbContext openIdContext
            ? new OpenIdModelCacheKey(openIdContext, designTime)
            : new ModelCacheKey(context, designTime);
    }
}
