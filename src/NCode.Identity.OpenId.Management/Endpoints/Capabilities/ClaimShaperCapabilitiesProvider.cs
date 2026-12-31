// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Authentication.ClaimShaping;
using NCode.Identity.OpenId.Management.Contracts.Capabilities;
using NCode.Mediator;

namespace NCode.Identity.OpenId.Management.Endpoints.Capabilities;

/// <summary>
/// Contributes the <c>claimShapers</c> section to the management capabilities document, projecting each registration
/// of the <see cref="IClaimShaperCatalog"/> so clients can discover which claim shapers a client may select.
/// </summary>
internal sealed class ClaimShaperCapabilitiesProvider(IClaimShaperCatalog claimShaperCatalog)
    : ICommandHandler<DiscoverManagementCapabilitiesCommand>
{
    /// <summary>
    /// The capability section name under which the claim shaper capabilities are published.
    /// </summary>
    public const string SectionName = "claimShapers";

    private IClaimShaperCatalog ClaimShaperCatalog { get; } = claimShaperCatalog;

    /// <inheritdoc />
    public ValueTask HandleAsync(
        DiscoverManagementCapabilitiesCommand command,
        CancellationToken cancellationToken
    )
    {
        var claimShapers = ClaimShaperCatalog
            .Registrations.Select(registration => new ClaimShaperCapabilityResource
            {
                Name = registration.Name,
                Stages = registration.Stages,
                Order = GetOrder(registration),
                IsRequired = registration.IsRequired,
            })
            .ToList();

        // First contributor wins, so a replacement provider registered earlier is not overwritten.
        command.Capabilities.TryAdd(SectionName, claimShapers);

        return ValueTask.CompletedTask;
    }

    private Dictionary<string, int> GetOrder(ClaimShaperRegistration registration)
    {
        var order = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var stage in registration.Stages)
        {
            var shapers = ClaimShaperCatalog.GetOrder(stage);
            order[stage] = IndexOf(shapers, registration.Name);
        }

        return order;
    }

    private static int IndexOf(IReadOnlyList<ClaimShaperRegistration> order, string name)
    {
        for (var i = 0; i < order.Count; i++)
        {
            if (string.Equals(order[i].Name, name, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }
}
