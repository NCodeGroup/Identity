// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Resolves the <see cref="IServerOwnedClaimTypeCatalog"/> as the host starts, so a server-owned claim type with a
/// blank name, or two of one name, stops the host rather than the first sign-in through an upstream provider.
/// </summary>
internal sealed class DefaultServerOwnedClaimTypeCatalogWarmup(IServiceProvider serviceProvider)
    : IHostedService
{
    private IServiceProvider ServiceProvider { get; } = serviceProvider;

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">A registered claim type has a blank name, or two claim types have
    /// the same name.</exception>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        ServiceProvider.GetRequiredService<IServerOwnedClaimTypeCatalog>();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
