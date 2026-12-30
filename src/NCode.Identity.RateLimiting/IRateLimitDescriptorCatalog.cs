// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// Provides the registered <see cref="RateLimitDescriptor"/> instances by the surface whose requests they count and the
/// stage that judges them.
/// </summary>
// See ADR-1246.
internal interface IRateLimitDescriptorCatalog
{
    /// <summary>
    /// Gets the descriptors of a surface's stage in the order they are judged: by
    /// <see cref="RateLimitDescriptor.Order"/>, then by <see cref="RateLimitDescriptor.Name"/>.
    /// </summary>
    /// <param name="surface">The name of the surface whose request is judged.</param>
    /// <param name="stage">The name of the stage, such as one of the <see cref="RateLimitStages"/>.</param>
    /// <returns>The descriptors of the surface's stage, which is empty when none registered for it.</returns>
    ImmutableArray<RateLimitDescriptor> GetStage(string surface, string stage);

    /// <summary>
    /// Gets the names of the registered descriptors, compared ordinally.
    /// </summary>
    IReadOnlySet<string> Names { get; }

    /// <summary>
    /// Gets the registered descriptor of a name, if any.
    /// </summary>
    /// <param name="name">The name of the descriptor, compared ordinally.</param>
    /// <param name="descriptor">The registered descriptor of <paramref name="name"/>, or <see langword="null"/> when
    /// none is registered.</param>
    /// <returns><see langword="true"/> when a registered descriptor has <paramref name="name"/>; otherwise,
    /// <see langword="false"/>.</returns>
    bool TryGet(string name, [NotNullWhen(true)] out RateLimitDescriptor? descriptor);
}
