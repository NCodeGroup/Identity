// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using NCode.Identity.Settings;
using NCode.Jose.Json;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Provides the default implementation of <see cref="IConnectionClaimMappingValidator"/>.
/// </summary>
// See ADR-1564.
internal class DefaultConnectionClaimMappingValidator(
    IServerOwnedClaimTypeCatalog serverOwnedClaimTypeCatalog
) : IConnectionClaimMappingValidator
{
    /// <summary>
    /// Validates a member that is either true or false.
    /// </summary>
    /// <param name="member">The member.</param>
    /// <returns>A description of why the member is invalid, or <see langword="null"/>.</returns>
    private static string? ValidateSwitch(JsonProperty member) =>
        member.Value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? null
            : $"The '{member.Name}' member of the claim mapping must be true or false.";

    /// <summary>
    /// Validates the list of the domains the connection's provider is trusted for.
    /// </summary>
    /// <param name="member">The member that holds the list.</param>
    /// <returns>A description of why the list is invalid, or <see langword="null"/>.</returns>
    private static string? ValidateTrustedEmailDomains(JsonProperty member)
    {
        if (member.Value.ValueKind != JsonValueKind.Array)
        {
            return $"The '{member.Name}' member of the claim mapping must be a list of domain names.";
        }

        foreach (var item in member.Value.EnumerateArray())
        {
            if (!item.TryGetValue<string>(out var domain))
            {
                return $"The '{member.Name}' member of the claim mapping must be a list of domain names.";
            }

            if (!EmailDomains.TryNormalize(domain, out _))
            {
                return $"The '{member.Name}' member of the claim mapping lists '{domain}', which is not a domain name. An entry names one domain, without a wildcard.";
            }
        }

        return null;
    }

    /// <summary>
    /// Determines whether a value is a list of at least one upstream claim type.
    /// </summary>
    /// <param name="sources">The value of an entry of the mapping's claims.</param>
    /// <returns><see langword="true"/> when every item is a string that is not blank and there is at least
    /// one.</returns>
    private static bool IsSourceList(JsonElement sources) =>
        sources.ValueKind == JsonValueKind.Array
        && sources.GetArrayLength() > 0
        && sources
            .EnumerateArray()
            .All(item =>
                item.TryGetValue<string>(out var source) && !string.IsNullOrWhiteSpace(source)
            );

    private IServerOwnedClaimTypeCatalog ServerOwnedClaimTypeCatalog { get; } =
        serverOwnedClaimTypeCatalog;

    /// <inheritdoc />
    public string? Validate(JsonElement claimMapping, IReadOnlySettingCollection tenantSettings)
    {
        ArgumentNullException.ThrowIfNull(tenantSettings);

        if (claimMapping.ValueKind != JsonValueKind.Object)
        {
            return "The claim mapping must be a JSON object.";
        }

        foreach (var member in claimMapping.EnumerateObject())
        {
            var error = member.Name switch
            {
                ConnectionClaimMappingMembers.Claims => ValidateClaims(member, tenantSettings),
                ConnectionClaimMappingMembers.TrustedEmailDomains => ValidateTrustedEmailDomains(
                    member
                ),
                ConnectionClaimMappingMembers.TrustUnmarkedEmail
                or ConnectionClaimMappingMembers.TrustAuthenticationMethods => ValidateSwitch(
                    member
                ),
                _ => $"The claim mapping has an unknown member '{member.Name}'.",
            };
            if (error is not null)
            {
                return error;
            }
        }

        return null;
    }

    /// <summary>
    /// Validates the claim types the mapping produces and the sources of each.
    /// </summary>
    /// <param name="member">The member that holds them.</param>
    /// <param name="tenantSettings">The effective settings of the tenant that owns the connection.</param>
    /// <returns>A description of why the claims are invalid, or <see langword="null"/>.</returns>
    private string? ValidateClaims(JsonProperty member, IReadOnlySettingCollection tenantSettings)
    {
        if (member.Value.ValueKind != JsonValueKind.Object)
        {
            return $"The '{member.Name}' member of the claim mapping must be a JSON object that lists the upstream claim types of each claim type.";
        }

        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in member.Value.EnumerateObject())
        {
            var target = entry.Name;
            if (target.Length == 0 || target.Any(char.IsWhiteSpace))
            {
                return $"The '{member.Name}' member of the claim mapping has the claim type '{target}', which is empty or contains white space.";
            }

            if (ServerOwnedClaimTypeCatalog.IsServerOwned(target, tenantSettings))
            {
                return $"The '{member.Name}' member of the claim mapping has the claim type '{target}', which only the server states.";
            }

            if (!targets.Add(target))
            {
                return $"The '{member.Name}' member of the claim mapping has the claim type '{target}' more than once. Claim types are compared without regard to case.";
            }

            if (!IsSourceList(entry.Value))
            {
                return $"The '{member.Name}' member of the claim mapping must list at least one upstream claim type for '{target}'.";
            }
        }

        return null;
    }
}
