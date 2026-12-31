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
internal class ClaimShapingSettingDescriptorDataSource : ICollectionDataSource<SettingDescriptor>
{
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
            // left out.
            yield return new SettingDescriptor<IReadOnlyCollection<string>>
            {
                Name = OpenIdSettingNames.ClaimShapers,
                AppliesTo = TenantsAndClients,
                IsDiscoverable = false,
                OnMerge = SettingMerge.Intersect,
            };
        }
    }
}
