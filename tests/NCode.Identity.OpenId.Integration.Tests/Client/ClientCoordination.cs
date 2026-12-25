// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using NCode.Coordination;

namespace NCode.Identity.OpenId.Integration.Tests.Client;

/// <summary>
/// Registers the coordination services that a client container needs, since <c>AddOpenIdClientLibrary</c> does not: the
/// logout-token validator records each handled token in the <see cref="IRecordService"/>.
/// </summary>
internal static class ClientCoordination
{
    /// <summary>
    /// The cluster that the host options name.
    /// </summary>
    public const string Cluster = "client";

    /// <summary>
    /// Registers the in-process provider as a single node, and the host options that name <see cref="Cluster"/>.
    /// </summary>
    /// <param name="serviceCollection">The service collection to register the services in.</param>
    public static void AddSingleNode(IServiceCollection serviceCollection)
    {
        var binding = new ProviderBinding(InProcessCoordinationBuilderExtensions.ProviderName);
        serviceCollection.AddMetrics();
        serviceCollection.AddCoordination(builder =>
            builder.AddInProcessProvider().UseSingleNode().Bind(binding)
        );
        serviceCollection.Configure<CoordinationHostOptions>(options => options.Cluster = Cluster);
    }
}
