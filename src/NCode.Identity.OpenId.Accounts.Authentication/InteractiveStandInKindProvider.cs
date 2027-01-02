// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Authentication.Interactive;

namespace NCode.Identity.OpenId.Accounts.Authentication;

/// <summary>
/// Names the kinds of the <see cref="IInteractiveSecondFactorCatalog"/> that only stand in for an authenticator: those
/// that are not standalone and raise the authentication context, such as a set of recovery codes.
/// </summary>
// See ADR-1566.
internal sealed class InteractiveStandInKindProvider(IInteractiveSecondFactorCatalog catalog)
    : ILocalAccountStandInKindProvider
{
    /// <summary>
    /// Gets the catalog of the registered kinds.
    /// </summary>
    private IInteractiveSecondFactorCatalog Catalog { get; } = catalog;

    /// <inheritdoc />
    public IEnumerable<string> GetStandInKinds()
    {
        foreach (var factor in Catalog.Factors)
        {
            if (!factor.IsStandalone && factor.RaisesAuthenticationContext)
                yield return factor.Kind;
        }
    }
}
