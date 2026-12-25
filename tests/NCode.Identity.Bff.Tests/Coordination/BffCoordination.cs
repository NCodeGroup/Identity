// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NCode.Coordination;

namespace NCode.Identity.Bff.Tests.Coordination;

/// <summary>
/// Composes NCode.Coordination's in-process provider on a single node for the BFF's tests.
/// </summary>
internal static class BffCoordination
{
    public const string Cluster = "bff-test";

    public static void AddSingleNodeCoordination(IServiceCollection serviceCollection)
    {
        var binding = new ProviderBinding(InProcessCoordinationBuilderExtensions.ProviderName);
        serviceCollection.AddLogging();
        serviceCollection.AddMetrics();
        serviceCollection.AddCoordination(builder =>
            builder.AddInProcessProvider().UseSingleNode().Bind(binding)
        );
        serviceCollection.Configure<CoordinationHostOptions>(options => options.Cluster = Cluster);
    }

    // The provider expires leases and records on the given clock.
    public static ServiceProvider CreateServiceProvider(TimeProvider timeProvider)
    {
        var serviceCollection = new ServiceCollection();
        var options = new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true };
        serviceCollection.AddSingleton(timeProvider);
        AddSingleNodeCoordination(serviceCollection);
        return serviceCollection.BuildServiceProvider(options);
    }

    public static IOptions<CoordinationHostOptions> CreateHostOptions()
    {
        var options = new CoordinationHostOptions { Cluster = Cluster };
        return Microsoft.Extensions.Options.Options.Create(options);
    }
}
