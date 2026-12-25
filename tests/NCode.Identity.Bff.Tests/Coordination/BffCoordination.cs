// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NCode.Coordination;
using NCode.Identity.Bff.Sessions;
using NCode.Identity.SharedState;

namespace NCode.Identity.Bff.Tests.Coordination;

/// <summary>
/// Composes NCode.Coordination's in-process provider on a single node for the BFF's tests. Two stores built over one
/// provider act as two nodes that share it.
/// </summary>
internal static class BffCoordination
{
    /// <summary>
    /// The cluster that the host options name.
    /// </summary>
    public const string Cluster = "bff-test";

    /// <summary>
    /// The keyspace that the session store keeps its records and sets in.
    /// </summary>
    public static Keyspace Keyspace { get; } = new(Cluster, ["bff"]);

    /// <summary>
    /// Registers the in-process provider on a single node and the host options that name <see cref="Cluster"/>.
    /// </summary>
    /// <param name="serviceCollection">The service collection to register the services in.</param>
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

    /// <summary>
    /// Builds a service provider that holds the in-process provider on a single node and the in-process value set.
    /// </summary>
    /// <param name="timeProvider">The clock that the provider expires records and set members by.</param>
    /// <returns>The service provider.</returns>
    public static ServiceProvider CreateServiceProvider(TimeProvider timeProvider)
    {
        var serviceCollection = new ServiceCollection();
        var options = new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true };
        serviceCollection.AddSingleton(timeProvider);
        serviceCollection.AddSharedStateServices().AddInProcessExpiringValueSet();
        AddSingleNodeCoordination(serviceCollection);
        return serviceCollection.BuildServiceProvider(options);
    }

    /// <summary>
    /// Creates a session store over the provider's records, sets and value set. Two stores over one provider act as two
    /// nodes.
    /// </summary>
    /// <param name="provider">The service provider that holds the in-process provider.</param>
    /// <returns>The session store.</returns>
    public static DefaultBffSessionStore CreateStore(IServiceProvider provider)
    {
        var records = provider.GetRequiredService<IRecordService>();
        var sets = provider.GetRequiredService<ISetService>();
        var values = provider.GetRequiredService<IExpiringValueSet>();
        var hostOptions = provider.GetRequiredService<IOptions<CoordinationHostOptions>>();
        var timeProvider = provider.GetRequiredService<TimeProvider>();
        return new DefaultBffSessionStore(records, sets, values, hostOptions, timeProvider);
    }

    /// <summary>
    /// Creates the host options that name <see cref="Cluster"/>.
    /// </summary>
    /// <returns>The host options.</returns>
    public static IOptions<CoordinationHostOptions> CreateHostOptions()
    {
        var options = new CoordinationHostOptions { Cluster = Cluster };
        return Microsoft.Extensions.Options.Options.Create(options);
    }
}
