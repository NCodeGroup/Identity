// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.Registration.AspNetCore;
using NCode.Mediator;
using NCode.Registration;

namespace NCode.Identity.OpenId.Management.Endpoints.Capabilities;

/// <summary>
/// Provides extension methods to configure the management capabilities discovery endpoint.
/// </summary>
internal static class DefaultRegistration
{
    extension(IEndpointGroupBuilder builder)
    {
        /// <summary>
        /// Registers the management capabilities discovery endpoint and its built-in capability providers.
        /// </summary>
        public void AddCapabilitiesEndpoint()
        {
            builder.AddEndpoint<CapabilitiesApiEndpointHandler>();

            // Capability providers compose the discovery document (ADR-1067); applications can register more.
            builder.ServiceCollection.TryAddEnumerableSingleton<
                ICommandHandler<DiscoverManagementCapabilitiesCommand>,
                SecretTypeCapabilitiesProvider
            >();
            builder.ServiceCollection.TryAddEnumerableSingleton<
                ICommandHandler<DiscoverManagementCapabilitiesCommand>,
                EccCurveCapabilitiesProvider
            >();
            builder.ServiceCollection.TryAddEnumerableSingleton<
                ICommandHandler<DiscoverManagementCapabilitiesCommand>,
                AlgorithmCapabilitiesProvider
            >();
            builder.ServiceCollection.TryAddEnumerableSingleton<
                ICommandHandler<DiscoverManagementCapabilitiesCommand>,
                RemoteKeyProviderCapabilitiesProvider
            >();
            builder.ServiceCollection.TryAddEnumerableSingleton<
                ICommandHandler<DiscoverManagementCapabilitiesCommand>,
                CellCapabilitiesProvider
            >();
            builder.ServiceCollection.TryAddEnumerableSingleton<
                ICommandHandler<DiscoverManagementCapabilitiesCommand>,
                ClaimShaperCapabilitiesProvider
            >();
        }
    }
}
