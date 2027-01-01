// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Authentication.ClaimShaping;
using NCode.Identity.OpenId.Settings;

namespace NCode.Identity.OpenId.Authentication.Clients.Coherence;

/// <summary>
/// Checks that every claim shaper a client's effective settings select, <c>claim_shapers</c>, is registered with the
/// claim shaper catalog: a selection that names no registered shaper could never apply.
/// </summary>
// See ADR-1570 and ADR-1206.
internal sealed class ClaimShaperSelectionCoherenceRule(IClaimShaperCatalog catalog)
    : IClientCoherenceRule
{
    /// <summary>
    /// Gets the names of the settings the rule reads, which is the claim-shaper selection alone.
    /// </summary>
    private static string[] SelectionSettingNames { get; } = [OpenIdSettingNames.ClaimShapers];

    /// <summary>
    /// Gets the name of the setting that selects the claim shapers that apply to a client.
    /// </summary>
    public IReadOnlyCollection<string> SettingNames => SelectionSettingNames;

    /// <summary>
    /// Finds the selected names that no registered claim shaper has.
    /// </summary>
    /// <param name="context">The registered and effective settings of the client.</param>
    /// <returns>One violation for each selected name that is not registered, or an empty list when the selection is
    /// unset or names only registered shapers.</returns>
    public IReadOnlyList<ClientCoherenceViolation> FindViolations(ClientCoherenceContext context)
    {
        if (!context.EffectiveSettings.TryGetValue(OpenIdSettingKeys.ClaimShapers, out var names))
            return [];

        var registered = catalog
            .Registrations.Select(registration => registration.Name)
            .ToHashSet(StringComparer.Ordinal);

        return
        [
            .. names
                .Where(name => !registered.Contains(name))
                .Select(name => new ClientCoherenceViolation(
                    OpenIdSettingNames.ClaimShapers,
                    name,
                    OpenIdSettingNames.ClaimShapers
                )
                {
                    Description = $"The claim shaper '{name}' is not registered.",
                }),
        ];
    }
}
