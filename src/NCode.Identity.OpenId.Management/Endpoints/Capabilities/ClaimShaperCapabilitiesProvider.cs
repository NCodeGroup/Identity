// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Authentication.ClaimShaping;
using NCode.Identity.OpenId.Management.Contracts.Capabilities;
using NCode.Mediator;

namespace NCode.Identity.OpenId.Management.Endpoints.Capabilities;

/// <summary>
/// Contributes the <c>claimShapers</c> section to the management capabilities document, projecting each registration of
/// the <see cref="IClaimShaperCatalog"/> so clients can discover which claim shapers a client may select.
/// </summary>
internal sealed class ClaimShaperCapabilitiesProvider(IClaimShaperCatalog claimShaperCatalog)
    : ICommandHandler<DiscoverManagementCapabilitiesCommand>
{
    /// <summary>
    /// The capability section name under which the claim shaper capabilities are published.
    /// </summary>
    public const string SectionName = "claimShapers";

    /// <summary>
    /// Gets the catalog that holds the registered claim shapers and their order at each stage.
    /// </summary>
    private IClaimShaperCatalog ClaimShaperCatalog { get; } = claimShaperCatalog;

    /// <inheritdoc />
    public ValueTask HandleAsync(
        DiscoverManagementCapabilitiesCommand command,
        CancellationToken cancellationToken
    )
    {
        var registrations = ClaimShaperCatalog.Registrations;
        var positions = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        var stages = registrations
            .SelectMany(registration => registration.Stages)
            .Distinct(StringComparer.Ordinal);
        foreach (var stage in stages)
        {
            var shapers = ClaimShaperCatalog.GetOrder(stage);
            for (var i = 0; i < shapers.Count; i++)
            {
                var shaper = shapers[i];
                if (!positions.TryGetValue(shaper.Name, out var order))
                {
                    order = new Dictionary<string, int>(StringComparer.Ordinal);
                    positions[shaper.Name] = order;
                }

                order[stage] = i;
            }
        }

        var claimShapers = registrations
            .Select(registration => new ClaimShaperCapabilityResource
            {
                Name = registration.Name,
                Stages = registration.Stages,
                Order =
                    positions.GetValueOrDefault(registration.Name)
                    ?? new Dictionary<string, int>(StringComparer.Ordinal),
                IsRequired = registration.IsRequired,
            })
            .ToList();

        // First contributor wins, so a replacement provider registered earlier is not overwritten.
        command.Capabilities.TryAdd(SectionName, claimShapers);

        return ValueTask.CompletedTask;
    }
}
