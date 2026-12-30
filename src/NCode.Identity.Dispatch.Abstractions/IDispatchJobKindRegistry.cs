// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;

namespace NCode.Identity.Dispatch;

/// <summary>
/// Provides the registered <see cref="DispatchJobKind"/>s, by name and by job type, so a dispatcher stores a job under
/// its kind's name and runs a stored job by its kind.
/// </summary>
// See ADR-1558.
[PublicAPI]
public interface IDispatchJobKindRegistry
{
    /// <summary>
    /// Gets every registered kind.
    /// </summary>
    IReadOnlyCollection<DispatchJobKind> Kinds { get; }

    /// <summary>
    /// Gets the kind registered under <paramref name="name"/>.
    /// </summary>
    /// <param name="name">The name of the kind.</param>
    /// <param name="kind">The kind, or <see langword="null"/> when no kind has the name.</param>
    /// <returns><see langword="true"/> when a kind has the name; otherwise, <see langword="false"/>.</returns>
    bool TryGetKind(string name, [NotNullWhen(true)] out DispatchJobKind? kind);

    /// <summary>
    /// Gets the kind whose jobs are of type <paramref name="jobType"/>.
    /// </summary>
    /// <param name="jobType">The type of the job.</param>
    /// <returns>The registered <see cref="DispatchJobKind"/>.</returns>
    /// <exception cref="InvalidOperationException">Thrown when no kind is registered for
    /// <paramref name="jobType"/>.</exception>
    DispatchJobKind GetKind(Type jobType);
}
