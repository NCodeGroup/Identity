// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using NCode.LiveCollections;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// Provides the default implementation of <see cref="IRateLimitDescriptorCatalog"/> over the registered
/// <see cref="RateLimitDescriptor"/> data sources.
/// </summary>
/// <remarks>
/// <para>
/// The descriptors are static, so the constructor reads each data source once and does not watch its change token.
/// </para>
/// <para>
/// The constructor throws an <see cref="InvalidOperationException"/> when a data source contributes a null descriptor,
/// and one that names the descriptor when the registered descriptors are inconsistent: a name, a surface or a stage is
/// empty or contains whitespace, two descriptors share a name, a descriptor names no surface, a window is not positive,
/// a default limit is below 1, or a selector is missing.
/// </para>
/// </remarks>
// See ADR-1246.
internal sealed class DefaultRateLimitDescriptorCatalog : IRateLimitDescriptorCatalog
{
    private FrozenDictionary<
        (string Surface, string Stage),
        ImmutableArray<RateLimitDescriptor>
    > DescriptorsByStage { get; }

    /// <summary>
    /// Gets the names of the registered descriptors.
    /// </summary>
    private FrozenSet<string> Names { get; }

    /// <summary>
    /// Gets the registered descriptors by their ordinal name.
    /// </summary>
    private FrozenDictionary<string, RateLimitDescriptor> DescriptorsByName { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="DefaultRateLimitDescriptorCatalog"/> class.
    /// </summary>
    /// <param name="dataSources">The data sources that contribute the rate-limit descriptors.</param>
    public DefaultRateLimitDescriptorCatalog(
        IEnumerable<ICollectionDataSource<RateLimitDescriptor>> dataSources
    )
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var descriptorsByName = new Dictionary<string, RateLimitDescriptor>(StringComparer.Ordinal);
        var descriptorsByStage = new Dictionary<(string, string), List<RateLimitDescriptor>>();

        foreach (var dataSource in dataSources)
        {
            foreach (var descriptor in dataSource.Collection)
            {
                if (descriptor is null)
                    throw new InvalidOperationException(
                        "A rate-limit descriptor data source contributed a null descriptor."
                    );

                Validate(descriptor, names);
                descriptorsByName.Add(descriptor.Name, descriptor);

                foreach (var surface in descriptor.Surfaces.Distinct(StringComparer.Ordinal))
                {
                    var key = (surface, descriptor.Stage);
                    if (!descriptorsByStage.TryGetValue(key, out var stageDescriptors))
                    {
                        stageDescriptors = [];
                        descriptorsByStage.Add(key, stageDescriptors);
                    }

                    stageDescriptors.Add(descriptor);
                }
            }
        }

        Names = names.ToFrozenSet(StringComparer.Ordinal);
        DescriptorsByName = descriptorsByName.ToFrozenDictionary(StringComparer.Ordinal);
        DescriptorsByStage = descriptorsByStage.ToFrozenDictionary(
            static pair => pair.Key,
            static pair =>
                pair.Value.OrderBy(static descriptor => descriptor.Order)
                    .ThenBy(static descriptor => descriptor.Name, StringComparer.Ordinal)
                    .ToImmutableArray()
        );
    }

    /// <inheritdoc />
    public ImmutableArray<RateLimitDescriptor> GetStage(string surface, string stage) =>
        DescriptorsByStage.TryGetValue((surface, stage), out var descriptors) ? descriptors : [];

    /// <inheritdoc />
    IReadOnlySet<string> IRateLimitDescriptorCatalog.Names => Names;

    /// <inheritdoc />
    public bool TryGet(string name, [NotNullWhen(true)] out RateLimitDescriptor? descriptor) =>
        DescriptorsByName.TryGetValue(name, out descriptor);

    /// <summary>
    /// Determines whether a name of a descriptor, a surface or a stage is empty or contains whitespace.
    /// </summary>
    /// <param name="value">The name to check.</param>
    /// <returns><see langword="true"/> when <paramref name="value"/> is <see langword="null"/>, empty or contains
    /// whitespace; otherwise, <see langword="false"/>.</returns>
    private static bool IsBlank(string? value) =>
        string.IsNullOrEmpty(value) || value.Any(char.IsWhiteSpace);

    /// <summary>
    /// Checks one registered descriptor and adds its name to the names seen so far.
    /// </summary>
    /// <param name="descriptor">The descriptor to check.</param>
    /// <param name="names">The names of the descriptors checked so far.</param>
    /// <exception cref="InvalidOperationException">The descriptor is inconsistent, as the remarks of
    /// <see cref="DefaultRateLimitDescriptorCatalog"/> list.</exception>
    private static void Validate(RateLimitDescriptor descriptor, HashSet<string> names)
    {
        var name = descriptor.Name;
        if (IsBlank(name))
            throw new InvalidOperationException(
                "A rate-limit descriptor must have a name that is not empty and contains no whitespace."
            );

        if (descriptor.Surfaces.IsDefaultOrEmpty)
            throw new InvalidOperationException(
                $"The rate limit '{name}' must name at least one surface."
            );

        if (descriptor.Surfaces.Any(IsBlank))
            throw new InvalidOperationException(
                $"The rate limit '{name}' must name surfaces that are not empty and contain no whitespace."
            );

        if (IsBlank(descriptor.Stage))
            throw new InvalidOperationException(
                $"The rate limit '{name}' must have a stage that is not empty and contains no whitespace."
            );

        if (!names.Add(name))
            throw new InvalidOperationException($"More than one rate limit is named '{name}'.");

        if (descriptor.Window <= TimeSpan.Zero)
            throw new InvalidOperationException(
                $"The rate limit '{name}' must have a window longer than zero."
            );

        if (descriptor.DefaultLimit is < 1)
            throw new InvalidOperationException(
                $"The rate limit '{name}' must have a default limit of at least 1, or none."
            );

        if (descriptor.PartitionValueSelector is null)
            throw new InvalidOperationException(
                $"The rate limit '{name}' must have a partition value selector."
            );
    }
}
