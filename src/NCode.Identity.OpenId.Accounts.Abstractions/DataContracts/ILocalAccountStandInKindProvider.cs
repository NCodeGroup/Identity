// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Accounts.DataContracts;

/// <summary>
/// Names the kinds of stored credentials that only stand in for an authenticator and go with the last one.
/// </summary>
// See ADR-1566.
[PublicAPI]
public interface ILocalAccountStandInKindProvider
{
    /// <summary>
    /// Gets the kinds of the stored credentials that only stand in for an authenticator.
    /// </summary>
    /// <returns>The kinds.</returns>
    IEnumerable<string> GetStandInKinds();
}
