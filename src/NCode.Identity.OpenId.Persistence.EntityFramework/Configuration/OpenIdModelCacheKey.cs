// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Configuration;

/// <summary>
/// Identifies a model by its context's type, by whether it is the design-time model, and by the types of its
/// contributors in the order they configure it.
/// </summary>
/// <param name="context">The context whose model the key identifies.</param>
/// <param name="designTime">Whether the model is the design-time model.</param>
// See ADR-1052.
internal sealed class OpenIdModelCacheKey(OpenIdDbContext context, bool designTime)
    : ModelCacheKey(context, designTime)
{
    private ImmutableArray<Type> ContributorTypes { get; } =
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
