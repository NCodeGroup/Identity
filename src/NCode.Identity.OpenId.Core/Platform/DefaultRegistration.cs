// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NCode.Identity.OpenId.Coordination;
using NCode.Mediator;
using NCode.Registration;

namespace NCode.Identity.OpenId.Platform;

/// <summary>
/// Provides extension methods to configure services for the platform.
/// </summary>
internal static class DefaultRegistration
{
    /// <param name="builder">The <see cref="IServiceBuilder"/> to configure services for
    /// <see cref="OpenIdCoreLibrary"/>.</param>
    extension(IServiceBuilder<OpenIdCoreLibrary> builder)
    {
        /// <summary>
        /// Configures the platform services.
        /// </summary>
        /// <returns>The <see cref="IServiceBuilder{T}"/> instance for method chaining.</returns>
        public IServiceBuilder<OpenIdCoreLibrary> AddPlatformServices()
        {
            var serviceCollection = builder.ServiceCollection;

            serviceCollection.TryAddSingleton<
                IOpenIdPlatformFactory,
                DefaultOpenIdPlatformFactory
            >();
            serviceCollection.TryAddSingleton<
                IOpenIdPlatformProvider,
                DefaultOpenIdPlatformProvider
            >();

            serviceCollection.TryAddSingleton(TimeProvider.System);
            serviceCollection.TryAddSingleton<
                IMaterializedPlatformRegistry,
                DefaultMaterializedPlatformRegistry
            >();

            // Background work in another package waits for the platform through the public accessor (ADR-1223).
            serviceCollection.TryAddSingleton<IMaterializedPlatformAccessor>(serviceProvider =>
                serviceProvider.GetRequiredService<IMaterializedPlatformRegistry>()
            );

            // A committed platform settings change is applied on this replica before the write returns and then
            // announced to every replica (ADR-1412).
            serviceCollection.TryAddEnumerableSingleton<
                ICommandHandler<PlatformSettingsChangedCommand>,
                PlatformSettingsChangedHandler
            >();

            // A platform settings change announced on its change notification topic makes every replica read the
            // committed settings again, so each serves the change rather than only the one that made it (ADR-1412).
            serviceCollection.TryAddEnumerableSingleton<
                IChangeNotificationHandler,
                PlatformSettingsChangeNotificationHandler
            >();

            // A platform or tenant interval that a timer refuses stops the host when it starts instead of failing the
            // first time a timer is created (ADR-1137).
            serviceCollection.AddOptions<OpenIdOptions>().ValidateOnStart();
            serviceCollection.AddOptionsValidator<OpenIdOptions, OpenIdIntervalsOptionsValidator>();

            return builder;
        }
    }
}
