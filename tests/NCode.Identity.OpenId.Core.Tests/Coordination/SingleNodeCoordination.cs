// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NCode.Coordination;
using NCode.Identity.OpenId.Authentication.Coordination;

namespace NCode.Identity.OpenId.Core.Tests.Coordination;

/// <summary>
/// Composes the in-process coordination provider for a single node, whose primitives several feature instances share as
/// the nodes of one deployment share a networked provider.
/// </summary>
internal static class SingleNodeCoordination
{
    /// <summary>
    /// Gets the cluster the tenant keyspaces belong to.
    /// </summary>
    public const string Cluster = "test";

    /// <summary>
    /// Builds a service provider whose coordination primitives are the in-process provider's.
    /// </summary>
    /// <param name="timeProvider">The clock the provider expires keys by.</param>
    /// <returns>The service provider, which the caller disposes.</returns>
    public static ServiceProvider CreateServiceProvider(TimeProvider timeProvider)
    {
        var binding = new ProviderBinding(InProcessCoordinationBuilderExtensions.ProviderName);

        var serviceCollection = new ServiceCollection();
        serviceCollection.AddSingleton(timeProvider);
        serviceCollection.AddLogging();
        serviceCollection.AddMetrics();
        serviceCollection.AddCoordination(builder =>
            builder.AddInProcessProvider().UseSingleNode().Bind(binding)
        );

        return serviceCollection.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }
        );
    }

    /// <summary>
    /// Creates the host options of the <see cref="Cluster"/> cluster.
    /// </summary>
    /// <returns>The host options.</returns>
    public static IOptions<CoordinationHostOptions> CreateHostOptions()
    {
        var hostOptions = new CoordinationHostOptions { Cluster = Cluster };
        return Options.Create(hostOptions);
    }

    /// <summary>
    /// Creates the tenant keyspaces of the <see cref="Cluster"/> cluster.
    /// </summary>
    /// <returns>The tenant keyspaces.</returns>
    public static TenantKeyspaces CreateTenantKeyspaces()
    {
        var options = CreateHostOptions();
        return new TenantKeyspaces(options);
    }
}
