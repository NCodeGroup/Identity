// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using NCode.LiveCollections;
using NCode.Registration;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Provides extension methods to configure the connection services.
/// </summary>
internal static class DefaultRegistration
{
    /// <param name="builder">The <see cref="IServiceBuilder"/> to configure services for
    /// <see cref="OpenIdCoreLibrary"/>.</param>
    extension(IServiceBuilder<OpenIdCoreLibrary> builder)
    {
        /// <summary>
        /// Configures the connection strategy catalog, the connection resolver and the provider of the credentials a
        /// connection presents upstream. A strategy is a registered <see cref="IConnectionStrategy"/>, one class per
        /// strategy.
        /// </summary>
        /// <returns>The <see cref="IServiceBuilder{T}"/> instance for method chaining.</returns>
        /// <remarks>
        /// It also registers the services that turn what an upstream provider asserted into a principal: the claim
        /// types the server owns, the validator and the mapper of a connection's claim mapping, and the principal
        /// factory.
        /// </remarks>
        // See ADR-1535 and ADR-1564.
        public IServiceBuilder<OpenIdCoreLibrary> AddConnectionServices()
        {
            var serviceCollection = builder.ServiceCollection;

            serviceCollection.TryAddSingleton<
                IConnectionStrategyCatalog,
                DefaultConnectionStrategyCatalog
            >();
            serviceCollection.TryAddEnumerableSingleton<
                IHostedService,
                DefaultConnectionStrategyCatalogWarmup
            >();
            serviceCollection.TryAddSingleton<IConnectionResolver, DefaultConnectionResolver>();
            serviceCollection.TryAddSingleton<
                IConnectionCredentialProvider,
                DefaultConnectionCredentialProvider
            >();
            serviceCollection.TryAddEnumerableSingleton<
                IConnectionDependentSource,
                FederatedIdentityConnectionDependentSource
            >();

            // A claim type the server owns is registered data, so a package that stamps a claim of its own adds one
            // more data source and no connection can map an upstream claim onto it (ADR-1564).
            serviceCollection.TryAddEnumerableSingleton<
                ICollectionDataSource<ServerOwnedClaimType>,
                DefaultServerOwnedClaimTypeDataSource
            >();
            serviceCollection.TryAddSingleton<
                IServerOwnedClaimTypeCatalog,
                DefaultServerOwnedClaimTypeCatalog
            >();
            serviceCollection.TryAddEnumerableSingleton<
                IHostedService,
                DefaultServerOwnedClaimTypeCatalogWarmup
            >();

            serviceCollection.TryAddSingleton(TimeProvider.System);
            serviceCollection.TryAddSingleton<
                IConnectionClaimMappingValidator,
                DefaultConnectionClaimMappingValidator
            >();
            serviceCollection.TryAddSingleton<
                IConnectionClaimMapper,
                DefaultConnectionClaimMapper
            >();
            serviceCollection.TryAddSingleton<
                IUpstreamPrincipalFactory,
                DefaultUpstreamPrincipalFactory
            >();

            return builder;
        }
    }
}
