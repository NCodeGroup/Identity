// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.Settings;
using NCode.Jose;

namespace NCode.Identity.OpenId.Accounts;

/// <summary>
/// Answers which claim types a local account may hold. A path that takes an account's claims from a request or a
/// configuration refuses a claim of any other type, and a path that builds a principal or a UserInfo response from them
/// drops it, whichever store they come from.
/// </summary>
// See ADR-1051.
[PublicAPI]
public static class LocalAccountClaimTypes
{
    /// <summary>
    /// Determines whether a local account may hold a claim of a type. It may hold neither <c>name</c>, which is the
    /// account's <see cref="PersistedLocalAccount.DisplayName"/>, nor a claim type that the server states about a
    /// token, a session or an authentication.
    /// </summary>
    /// <param name="serverOwnedClaimTypeCatalog">The catalog of the claim types the server owns.</param>
    /// <param name="claimType">The claim type to check, compared without regard to case.</param>
    /// <param name="settings">The effective settings of the account's connection.</param>
    /// <returns><see langword="true"/> when a local account may hold a claim of the type; otherwise,
    /// <see langword="false"/>.</returns>
    public static bool CanHold(
        IServerOwnedClaimTypeCatalog serverOwnedClaimTypeCatalog,
        string claimType,
        IReadOnlySettingCollection settings
    )
    {
        return !string.Equals(
                claimType,
                JoseClaimNames.Payload.Name,
                StringComparison.OrdinalIgnoreCase
            ) && serverOwnedClaimTypeCatalog.CanLocalAccountHold(claimType, settings);
    }
}
