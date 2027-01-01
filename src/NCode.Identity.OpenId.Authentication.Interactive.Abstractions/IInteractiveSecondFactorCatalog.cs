// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// Holds the registered second-factor kinds.
/// </summary>
// See ADR-1566.
[PublicAPI]
public interface IInteractiveSecondFactorCatalog
{
    /// <summary>
    /// Gets the registered kinds, ordered by <see cref="IInteractiveSecondFactor.Order"/> and then by
    /// <see cref="IInteractiveSecondFactor.Kind"/>.
    /// </summary>
    IReadOnlyList<IInteractiveSecondFactor> Factors { get; }

    /// <summary>
    /// Finds the registered kind with a name.
    /// </summary>
    /// <param name="kind">The name of the kind.</param>
    /// <param name="factor">The registered kind when found; otherwise, <see langword="null"/>.</param>
    /// <returns>
    /// <see langword="true"/> when a kind with the name is registered; otherwise, <see langword="false"/>.
    /// </returns>
    bool TryGet(string kind, [NotNullWhen(true)] out IInteractiveSecondFactor? factor);
}
