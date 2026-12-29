// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using NCode.Coordination;

namespace NCode.Identity.OpenId.Integration.Tests.Infrastructure;

/// <summary>
/// Creates the counter service that several test hosts share as the replicas of one deployment, so a rate limit's count
/// holds across them.
/// </summary>
public static class SharedCounters
{
    /// <summary>
    /// Creates the counter service of one in-process coordination provider, which several hosts share as the nodes of
    /// one cluster.
    /// </summary>
    /// <returns>The shared counter service.</returns>
    public static ICounterService Create()
    {
        var serviceCollection = new ServiceCollection();
        var binding = new ProviderBinding(InProcessCoordinationBuilderExtensions.ProviderName);
        serviceCollection.AddLogging();
        serviceCollection.AddMetrics();
        serviceCollection.AddCoordination(builder =>
            builder.AddInProcessProvider().UseSingleNode().Bind(binding)
        );
        var serviceProvider = serviceCollection.BuildServiceProvider();
        return serviceProvider.GetRequiredService<ICounterService>();
    }
}
