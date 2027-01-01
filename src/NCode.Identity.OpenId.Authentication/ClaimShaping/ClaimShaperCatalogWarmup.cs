// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace NCode.Identity.OpenId.Authentication.ClaimShaping;

/// <summary>
/// Resolves the <see cref="IClaimShaperCatalog"/> as the host starts, so two shapers of one name, a relation to a
/// shaper that isn't registered or a cycle of relations stops the host rather than the first request that shapes
/// claims.
/// </summary>
// See ADR-1570.
internal sealed class ClaimShaperCatalogWarmup(IServiceProvider serviceProvider) : IHostedService
{
    /// <summary>
    /// Gets the service provider that resolves the claim shaper catalog at startup.
    /// </summary>
    private IServiceProvider ServiceProvider { get; } = serviceProvider;

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">Two shapers have the same name, a relation names a shaper that isn't
    /// registered, or the relations form a cycle.</exception>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        ServiceProvider.GetRequiredService<IClaimShaperCatalog>();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
