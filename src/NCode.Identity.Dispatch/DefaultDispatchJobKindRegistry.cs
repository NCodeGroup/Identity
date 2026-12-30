// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;

namespace NCode.Identity.Dispatch;

/// <summary>
/// Provides the default implementation of <see cref="IDispatchJobKindRegistry"/> over the kinds that
/// <c>AddDispatchJobKind</c> and <c>AddDispatchJobHandler</c> register; <c>AddDispatchServices</c> registers it.
/// </summary>
// See ADR-1558.
internal sealed class DefaultDispatchJobKindRegistry : IDispatchJobKindRegistry
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DefaultDispatchJobKindRegistry"/> class, reading the registered
    /// kinds once and indexing them by name and by job type.
    /// </summary>
    /// <param name="kinds">The registered kinds.</param>
    /// <exception cref="InvalidOperationException">Thrown when two kinds share a name or a job type.</exception>
    public DefaultDispatchJobKindRegistry(IEnumerable<DispatchJobKind> kinds)
    {
        ArgumentNullException.ThrowIfNull(kinds);

        var allKinds = new List<DispatchJobKind>();
        var kindsByName = new Dictionary<string, DispatchJobKind>(StringComparer.Ordinal);
        var kindsByType = new Dictionary<Type, DispatchJobKind>();
        foreach (var kind in kinds)
        {
            if (!kindsByName.TryAdd(kind.Name, kind))
            {
                throw new InvalidOperationException(
                    $"More than one dispatch job kind is registered under the name '{kind.Name}'."
                );
            }

            if (!kindsByType.TryAdd(kind.JobType, kind))
            {
                throw new InvalidOperationException(
                    $"More than one dispatch job kind is registered for the job type '{kind.JobType}'."
                );
            }

            allKinds.Add(kind);
        }

        AllKinds = [.. allKinds];
        KindsByName = kindsByName.ToFrozenDictionary(StringComparer.Ordinal);
        KindsByType = kindsByType.ToFrozenDictionary();
    }

    /// <summary>
    /// Gets the registered kinds, in the order they were registered.
    /// </summary>
    private DispatchJobKind[] AllKinds { get; }

    /// <summary>
    /// Gets the registered kinds, keyed by their stable names.
    /// </summary>
    private FrozenDictionary<string, DispatchJobKind> KindsByName { get; }

    /// <summary>
    /// Gets the registered kinds, keyed by the types of their jobs.
    /// </summary>
    private FrozenDictionary<Type, DispatchJobKind> KindsByType { get; }

    /// <inheritdoc />
    public IReadOnlyCollection<DispatchJobKind> Kinds => AllKinds;

    /// <inheritdoc />
    public bool TryGetKind(string name, [NotNullWhen(true)] out DispatchJobKind? kind)
    {
        ArgumentNullException.ThrowIfNull(name);

        return KindsByName.TryGetValue(name, out kind);
    }

    /// <inheritdoc />
    public DispatchJobKind GetKind(Type jobType)
    {
        ArgumentNullException.ThrowIfNull(jobType);

        if (KindsByType.TryGetValue(jobType, out var kind))
            return kind;

        throw new InvalidOperationException(
            $"No dispatch job kind is registered for the job type '{jobType}'; register it with AddDispatchJobHandler."
        );
    }
}
