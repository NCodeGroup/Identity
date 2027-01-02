// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Provides the default implementation of <see cref="IConnectionStrategyCatalog"/> over the registered
/// <see cref="IConnectionStrategy"/> strategy collection. Strategies are keyed by their
/// <see cref="IConnectionStrategy.Name"/>.
/// </summary>
/// <remarks>
/// The registered set is validated when the catalog is composed: a strategy with a null, empty or whitespace name, a
/// name registered more than once, a blank or repeated <see cref="IConnectionStrategy.CredentialOptions"/> member, or
/// credential options that leave out the <see cref="IConnectionStrategy.IssuerOption"/>, or the
/// <see cref="ConnectionSignInMethods.Redirect"/> sign-in method without an <see cref="IRedirectConnectionStrategy"/>
/// is an error, never ignored.
/// </remarks>
// See ADR-1535.
internal sealed class DefaultConnectionStrategyCatalog(IEnumerable<IConnectionStrategy> strategies)
    : IConnectionStrategyCatalog
{
    /// <summary>
    /// Indexes the strategies by their names.
    /// </summary>
    /// <param name="strategies">The registered strategies.</param>
    /// <returns>The strategies keyed by name.</returns>
    /// <exception cref="InvalidOperationException">A strategy has no name, two strategies share a name, or a strategy's
    /// credential options are not valid, or a strategy declares the redirect sign-in method without implementing
    /// <see cref="IRedirectConnectionStrategy"/>.</exception>
    private static FrozenDictionary<string, IConnectionStrategy> Index(
        IEnumerable<IConnectionStrategy> strategies
    )
    {
        var strategiesByName = new Dictionary<string, IConnectionStrategy>(StringComparer.Ordinal);
        foreach (var strategy in strategies)
        {
            var name = strategy.Name;
            if (string.IsNullOrWhiteSpace(name))
            {
                var strategyType = strategy.GetType().FullName;
                throw new InvalidOperationException(
                    $"The connection strategy '{strategyType}' has a null, empty or whitespace name."
                );
            }

            EnsureCredentialOptions(strategy);
            EnsureSignInMethod(strategy);

            if (!strategiesByName.TryAdd(name, strategy))
            {
                throw new InvalidOperationException(
                    $"The connection strategy '{name}' is registered more than once."
                );
            }
        }

        return strategiesByName.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <summary>
    /// Checks that a strategy names each member of its credential options once, and its issuer among them when it
    /// presents a credential, because a promotion that replaced the issuer alone would point the credential at another
    /// provider.
    /// </summary>
    /// <param name="strategy">The strategy to check.</param>
    /// <exception cref="InvalidOperationException">The credential options are not valid.</exception>
    // See ADR-1563.
    private static void EnsureCredentialOptions(IConnectionStrategy strategy)
    {
        var credentialOptions = strategy.CredentialOptions;
        if (credentialOptions.Count == 0)
        {
            return;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var name in credentialOptions)
        {
            if (string.IsNullOrWhiteSpace(name) || !names.Add(name))
            {
                throw new InvalidOperationException(
                    $"The credential options of the connection strategy '{strategy.Name}' have a blank or repeated member '{name}'."
                );
            }
        }

        if (strategy.IssuerOption is { } issuerOption && !names.Contains(issuerOption))
        {
            throw new InvalidOperationException(
                $"The credential options of the connection strategy '{strategy.Name}' leave out its issuer option '{issuerOption}'."
            );
        }
    }

    /// <summary>
    /// Checks that a strategy that declares the redirect sign-in method implements the seam that method needs.
    /// </summary>
    /// <param name="strategy">The strategy to check.</param>
    /// <exception cref="InvalidOperationException">The strategy declares the redirect sign-in method without
    /// implementing <see cref="IRedirectConnectionStrategy"/>.</exception>
    // See ADR-1562.
    private static void EnsureSignInMethod(IConnectionStrategy strategy)
    {
        if (
            string.Equals(
                strategy.SignInMethod,
                ConnectionSignInMethods.Redirect,
                StringComparison.Ordinal
            ) && strategy is not IRedirectConnectionStrategy
        )
        {
            throw new InvalidOperationException(
                $"The connection strategy '{strategy.Name}' declares the sign-in method 'redirect' without implementing IRedirectConnectionStrategy."
            );
        }
    }

    private FrozenDictionary<string, IConnectionStrategy> StrategiesByName { get; } =
        Index(strategies);

    /// <inheritdoc />
    public IReadOnlyCollection<IConnectionStrategy> Strategies => StrategiesByName.Values;

    /// <inheritdoc />
    public bool TryGetStrategy(string name, [MaybeNullWhen(false)] out IConnectionStrategy strategy)
    {
        if (string.IsNullOrEmpty(name))
        {
            strategy = null;
            return false;
        }

        return StrategiesByName.TryGetValue(name, out strategy);
    }
}
