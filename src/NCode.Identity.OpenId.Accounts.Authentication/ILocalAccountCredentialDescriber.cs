// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Contexts;

namespace NCode.Identity.OpenId.Accounts.Authentication;

/// <summary>
/// Describes a stored credential of one kind to the security page, from its data. A kind whose stored credential shows
/// more than its metadata registers one, and the local accounts' manager lists each credential through the describer of
/// its kind.
/// </summary>
// See ADR-1566.
public interface ILocalAccountCredentialDescriber
{
    /// <summary>
    /// Gets the name of the kind of the credentials this describer describes.
    /// </summary>
    string Kind { get; }

    /// <summary>
    /// Describes a stored credential of the kind. It throws for data that can't be read, which then fails the listing.
    /// </summary>
    /// <param name="openIdContext">The context of the request.</param>
    /// <param name="credential">The stored credential.</param>
    /// <returns>What the credential's data shows.</returns>
    LocalAccountCredentialState Describe(
        OpenIdContext openIdContext,
        PersistedLocalAccountCredential credential
    );
}
