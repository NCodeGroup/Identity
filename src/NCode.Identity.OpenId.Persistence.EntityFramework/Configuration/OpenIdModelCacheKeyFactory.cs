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

    /// <summary>
    /// Identifies a model by its context's type, by whether it is the design-time model, and by the types of its
    /// contributors in the order they configure it.
    /// </summary>
    /// <param name="context">The context whose model the key identifies.</param>
    /// <param name="designTime">Whether the model is the design-time model.</param>
    private sealed class OpenIdModelCacheKey(OpenIdDbContext context, bool designTime)
        : ModelCacheKey(context, designTime)
    {
        private Type[] ContributorTypes { get; } =
        [.. context.ModelContributors.Select(contributor => contributor.GetType())];

        /// <inheritdoc />
        protected override bool Equals(ModelCacheKey other)
        {
            return base.Equals(other)
                && other is OpenIdModelCacheKey otherKey
                && ContributorTypes.SequenceEqual(otherKey.ContributorTypes);
        }

        /// <inheritdoc />
        public override int GetHashCode()
        {
            var baseHashCode = base.GetHashCode();
            var hashCode = new HashCode();
            hashCode.Add(baseHashCode);
            foreach (var contributorType in ContributorTypes)
            {
                hashCode.Add(contributorType);
            }

            return hashCode.ToHashCode();
        }
    }
}
