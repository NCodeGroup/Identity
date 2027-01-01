// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using Microsoft.Extensions.Primitives;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Settings;
using NCode.LiveCollections;

namespace NCode.Identity.OpenId.Authentication.ClaimShaping;

/// <summary>
/// Provides an additive <see cref="SettingDescriptor"/> data source for the claim-shaping setting, composed with the
/// base descriptor catalog from the core slice: the names of the registered claim shapers that apply to a tenant or a
/// client. The setting has no default, so every registered shaper applies when it is unset, and it is not advertised.
/// </summary>
// See ADR-1570.
internal class ClaimShapingSettingDescriptorDataSource(IClaimShaperCatalog claimShaperCatalog)
    : ICollectionDataSource<SettingDescriptor>
{
    /// <summary>
    /// Gets the registered claim shapers, whose names are the domain of the claim-shaping setting.
    /// </summary>
    private IClaimShaperCatalog ClaimShaperCatalog { get; } = claimShaperCatalog;

    /// <summary>
    /// Gets the setting scopes the claim-shaping setting applies to, the tenant and the client.
    /// </summary>
    private static ImmutableArray<string> TenantsAndClients { get; } =
    [OpenIdSettingScopes.Tenant, OpenIdSettingScopes.Client];

    /// <inheritdoc />
    public IChangeToken GetChangeToken() => NullChangeToken.Singleton;

    /// <inheritdoc />
    public IEnumerable<SettingDescriptor> Collection
    {
        get
        {
            // claim_shapers: the names of the registered claim shapers that apply. Unset applies every registered
            // shaper. Ceiling (Intersect): a client narrows the tenant's set and cannot add back a shaper the tenant
            // left out. A name must be registered at every entry point, so a tenant cannot store an unknown one
            // (ADR-1140).
            var names = new List<string>();
            foreach (var registration in ClaimShaperCatalog.Registrations)
            {
                names.Add(registration.Name);
            }

            var eachName = SettingRules.OneOf(names);
            yield return new SettingDescriptor<IReadOnlyCollection<string>>
            {
                Name = OpenIdSettingNames.ClaimShapers,
                AppliesTo = TenantsAndClients,
                Rule = SettingRules.Each(eachName),
                IsDiscoverable = false,
                OnMerge = SettingMerge.Intersect,
            };
        }
    }
}
