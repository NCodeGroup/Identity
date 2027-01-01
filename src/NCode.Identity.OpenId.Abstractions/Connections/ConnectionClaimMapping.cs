// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Serialization;
using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Says which claims of an upstream provider a connection copies, for which email domains it believes the provider, and
/// whether it believes the provider's authentication methods. Every strategy of an upstream provider embeds it in its
/// options as the member <see cref="ConnectionClaimMappingMembers.ClaimMapping"/> and validates it with
/// <see cref="IConnectionClaimMappingValidator"/>.
/// </summary>
// See ADR-1564.
[PublicAPI]
public sealed class ConnectionClaimMapping
{
    /// <summary>
    /// Gets each claim type the identity gets with the upstream claim types it is read from, or <see langword="null"/>
    /// when the strategy's default mapping applies. The first source the provider asserts supplies every value. An
    /// empty object maps no claim.
    /// </summary>
    [JsonPropertyName(ConnectionClaimMappingMembers.Claims)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, IReadOnlyList<string>>? Claims { get; init; }

    /// <summary>
    /// Gets the domains whose email addresses the connection's provider speaks for. An entry names one domain and
    /// covers no subdomain. It is empty by default, so no address of the connection counts as verified.
    /// </summary>
    [JsonPropertyName(ConnectionClaimMappingMembers.TrustedEmailDomains)]
    public IReadOnlyList<string> TrustedEmailDomains { get; init; } = [];

    /// <summary>
    /// Gets a value indicating whether an address in a trusted domain counts as verified when the provider asserts
    /// nothing about it, for a provider that owns the domain and sends no <c>email_verified</c> claim.
    /// </summary>
    [JsonPropertyName(ConnectionClaimMappingMembers.TrustUnmarkedEmail)]
    public bool TrustUnmarkedEmail { get; init; }

    /// <summary>
    /// Gets a value indicating whether the provider's authentication methods reach the <c>acr</c> and <c>amr</c> claims
    /// of the identity.
    /// </summary>
    [JsonPropertyName(ConnectionClaimMappingMembers.TrustAuthenticationMethods)]
    public bool TrustAuthenticationMethods { get; init; }

    /// <summary>
    /// Gets or sets the members that this version of the type does not know, so that they survive a round trip.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}
