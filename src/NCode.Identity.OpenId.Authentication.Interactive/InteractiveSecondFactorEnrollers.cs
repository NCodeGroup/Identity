// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// Indexes the registered <see cref="IInteractiveSecondFactorEnroller"/> implementations by their kind, in the order
/// the <see cref="IInteractiveSecondFactorCatalog"/> gives the kinds.
/// </summary>
// See ADR-1566.
internal sealed class InteractiveSecondFactorEnrollers
{
    /// <summary>
    /// Gets the enrollers by the kind each one enrolls.
    /// </summary>
    private Dictionary<string, IInteractiveSecondFactorEnroller> Lookup { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="InteractiveSecondFactorEnrollers"/> class.
    /// </summary>
    /// <param name="catalog">The registered second-factor kinds.</param>
    /// <param name="enrollers">The registered enrollers.</param>
    /// <exception cref="InvalidOperationException">An enroller names a kind that is not registered, or two enrollers
    /// name the same kind.</exception>
    public InteractiveSecondFactorEnrollers(
        IInteractiveSecondFactorCatalog catalog,
        IEnumerable<IInteractiveSecondFactorEnroller> enrollers
    )
    {
        Lookup = new Dictionary<string, IInteractiveSecondFactorEnroller>(StringComparer.Ordinal);
        foreach (var enroller in enrollers)
        {
            if (!catalog.TryGet(enroller.Kind, out _))
            {
                throw new InvalidOperationException(
                    $"An enroller names the second-factor kind '{enroller.Kind}', which is not registered."
                );
            }

            if (!Lookup.TryAdd(enroller.Kind, enroller))
            {
                throw new InvalidOperationException(
                    $"The second-factor kind '{enroller.Kind}' has two enrollers."
                );
            }
        }

        var ordered = new List<IInteractiveSecondFactorEnroller>(Lookup.Count);
        foreach (var factor in catalog.Factors)
        {
            if (Lookup.TryGetValue(factor.Kind, out var enroller))
                ordered.Add(enroller);
        }

        All = ordered;
    }

    /// <summary>
    /// Gets the enrollers, in the order of their kinds.
    /// </summary>
    public IReadOnlyList<IInteractiveSecondFactorEnroller> All { get; }

    /// <summary>
    /// Finds the enroller of a kind.
    /// </summary>
    /// <param name="kind">The name of the kind.</param>
    /// <param name="enroller">The enroller when one is registered; otherwise, <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when an enroller of the kind is registered.</returns>
    public bool TryGet(
        string kind,
        [NotNullWhen(true)] out IInteractiveSecondFactorEnroller? enroller
    ) => Lookup.TryGetValue(kind, out enroller);
}
