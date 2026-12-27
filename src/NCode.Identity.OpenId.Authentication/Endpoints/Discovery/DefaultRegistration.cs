// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Authentication.Endpoints.Discovery.Commands;
using NCode.Identity.OpenId.Authentication.Endpoints.Discovery.Handlers;
using NCode.Identity.Registration.AspNetCore;
using NCode.Mediator;
using NCode.Registration;

namespace NCode.Identity.OpenId.Authentication.Endpoints.Discovery;

/// <summary>
/// Provides extension methods to configure services and handlers for the OpenId Discovery endpoint.
/// </summary>
internal static class DefaultRegistration
{
    extension(IEndpointGroupBuilder builder)
    {
        /// <summary>
        /// Configures services and handlers for the OpenId Discovery endpoint.
        /// </summary>
        public void AddDiscoveryEndpoint()
        {
            builder.AddEndpoint<DefaultDiscoveryEndpointHandler>();

            var serviceCollection = builder.ServiceCollection;

            serviceCollection.TryAddEnumerableSingleton<
                ICommandHandler<DiscoverMetadataCommand>,
                DefaultDiscoverMetadataHandler
            >();

            serviceCollection.TryAddEnumerableSingleton<
                ICommandHandler<DiscoverMetadataCommand>,
                DefaultDiscoverScopesHandler
            >();

            serviceCollection.TryAddEnumerableSingleton<
                ICommandHandler<DiscoverMetadataCommand>,
                DefaultDiscoverSessionManagementHandler
            >();
        }
    }
}
