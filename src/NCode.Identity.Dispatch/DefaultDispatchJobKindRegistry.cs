// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;

namespace NCode.Identity.Dispatch;

/// <summary>
/// Provides the default implementation of <see cref="IDispatchJobKindRegistry"/> over the kinds that
/// <c>AddDispatchJobKind</c> and <c>AddDispatchJobHandler</c> register; <c>AddDispatchServices</c> registers it.
/// </summary>
/// <param name="kinds">The registered kinds.</param>
// See ADR-1558.
internal sealed class DefaultDispatchJobKindRegistry(IEnumerable<DispatchJobKind> kinds)
    : IDispatchJobKindRegistry
{
    private DispatchJobKind[] AllKinds { get; } = kinds.ToArray();

    private FrozenDictionary<string, DispatchJobKind> KindsByName { get; } =
        kinds.ToFrozenDictionary(kind => kind.Name, StringComparer.Ordinal);

    private FrozenDictionary<Type, DispatchJobKind> KindsByType { get; } =
        kinds.ToFrozenDictionary(kind => kind.JobType);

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
