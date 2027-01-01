// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// The <see cref="IInteractiveSecondFactorCatalog"/> that orders the registered second-factor kinds by
/// <see cref="IInteractiveSecondFactor.Order"/>, then by <see cref="IInteractiveSecondFactor.Kind"/>, and refuses a
/// registration that is ambiguous or that protects an account without raising the authentication context.
/// </summary>
// See ADR-1566.
internal sealed class DefaultInteractiveSecondFactorCatalog : IInteractiveSecondFactorCatalog
{
    /// <summary>
    /// Gets the registered second factors by their kind, compared ordinally.
    /// </summary>
    private Dictionary<string, IInteractiveSecondFactor> Lookup { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="DefaultInteractiveSecondFactorCatalog"/> class.
    /// </summary>
    /// <param name="factors">The registered second-factor kinds.</param>
    /// <exception cref="InvalidOperationException">A factor has no name, two factors have the same kind, or a factor is
    /// standalone and does not raise the authentication context.</exception>
    public DefaultInteractiveSecondFactorCatalog(IEnumerable<IInteractiveSecondFactor> factors)
    {
        ArgumentNullException.ThrowIfNull(factors);

        Lookup = new Dictionary<string, IInteractiveSecondFactor>(StringComparer.Ordinal);
        foreach (var factor in factors)
        {
            if (string.IsNullOrWhiteSpace(factor.Kind))
            {
                var typeName = factor.GetType().FullName;
                throw new InvalidOperationException(
                    $"A second-factor kind of type '{typeName}' has no name."
                );
            }

            if (!Lookup.TryAdd(factor.Kind, factor))
            {
                throw new InvalidOperationException(
                    $"The second-factor kind '{factor.Kind}' is registered twice."
                );
            }

            if (factor is { IsStandalone: true, RaisesAuthenticationContext: false })
            {
                throw new InvalidOperationException(
                    $"The second-factor kind '{factor.Kind}' protects an account by itself, so it must raise the authentication context."
                );
            }
        }

        Factors = Lookup
            .Values.OrderBy(factor => factor.Order)
            .ThenBy(factor => factor.Kind, StringComparer.Ordinal)
            .ToList();
    }

    /// <inheritdoc />
    public IReadOnlyList<IInteractiveSecondFactor> Factors { get; }

    /// <inheritdoc />
    public bool TryGet(string kind, [NotNullWhen(true)] out IInteractiveSecondFactor? factor)
    {
        ArgumentNullException.ThrowIfNull(kind);
        return Lookup.TryGetValue(kind, out factor);
    }
}
