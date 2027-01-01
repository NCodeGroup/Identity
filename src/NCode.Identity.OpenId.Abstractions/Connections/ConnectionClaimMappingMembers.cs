// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Contains the names of the JSON members that hold a connection's claim mapping.
/// </summary>
// See ADR-1564.
[PublicAPI]
public static class ConnectionClaimMappingMembers
{
    /// <summary>
    /// The member of a connection's options that holds its <see cref="ConnectionClaimMapping"/>.
    /// </summary>
    public const string ClaimMapping = "claim_mapping";

    /// <summary>
    /// The member of a mapping that names each claim type the identity gets and the upstream claim types it is read
    /// from.
    /// </summary>
    public const string Claims = "claims";

    /// <summary>
    /// The member of a mapping that lists the domains whose email addresses the connection's provider speaks for.
    /// </summary>
    public const string TrustedEmailDomains = "trusted_email_domains";

    /// <summary>
    /// The member of a mapping that says whether an address in a trusted domain counts as verified when the provider
    /// says nothing about it.
    /// </summary>
    public const string TrustUnmarkedEmail = "trust_unmarked_email";

    /// <summary>
    /// The member of a mapping that says whether the provider's authentication methods count as the server's own.
    /// </summary>
    public const string TrustAuthenticationMethods = "trust_authentication_methods";
}
