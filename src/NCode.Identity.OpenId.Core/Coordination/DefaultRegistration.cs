// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NCode.Registration;

namespace NCode.Identity.OpenId.Coordination;

/// <summary>
/// Provides extension methods to configure the services that carry change notifications between the nodes.
/// </summary>
internal static class DefaultRegistration
{
    /// <param name="builder">
    /// The <see cref="IServiceBuilder"/> to configure services for <see cref="OpenIdCoreLibrary"/>.
    /// </param>
    extension(IServiceBuilder<OpenIdCoreLibrary> builder)
    {
        /// <summary>
        /// Configures the change notification topics, the notifier and the subscriber. The composition root registers
        /// the coordination primitives themselves, and the host options that name the cluster the topics belong to, by
        /// <c>AddIdentityCoordination</c>.
        /// </summary>
        /// <returns>The <see cref="IServiceBuilder{T}"/> instance for method chaining.</returns>
        public IServiceBuilder<OpenIdCoreLibrary> AddCoordinationServices()
        {
            var serviceCollection = builder.ServiceCollection;

            serviceCollection.TryAddSingleton<ChangeNotificationTopics>();
            serviceCollection.TryAddSingleton<IChangeNotifier, ChangeNotifier>();
            serviceCollection.AddHostedService<ChangeNotificationSubscriber>();

            return builder;
        }
    }
}
