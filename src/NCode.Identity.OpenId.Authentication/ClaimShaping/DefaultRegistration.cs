// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Clients.Coherence;
using NCode.Identity.OpenId.Authentication.Endpoints.UserInfo.Commands;
using NCode.Identity.OpenId.Authentication.Metrics;
using NCode.Identity.OpenId.Authentication.Tokens.Commands;
using NCode.Identity.OpenId.Exceptions;
using NCode.Identity.Settings;
using NCode.LiveCollections;
using NCode.Mediator;
using NCode.Registration;

namespace NCode.Identity.OpenId.Authentication.ClaimShaping;

/// <summary>
/// Provides extension methods to configure the claim-shaping services.
/// </summary>
internal static class DefaultRegistration
{
    /// <param name="builder">The <see cref="IServiceBuilder"/> to configure services for
    /// <see cref="OpenIdAuthenticationLibrary"/>.</param>
    extension(IServiceBuilder<OpenIdAuthenticationLibrary> builder)
    {
        /// <summary>
        /// Configures the catalog, the runner, the token handlers and the exception translator of claim shaping.
        /// </summary>
        /// <returns>The <see cref="IServiceBuilder{T}"/> instance for method chaining.</returns>
        public IServiceBuilder<OpenIdAuthenticationLibrary> AddClaimShapingServices()
        {
            var serviceCollection = builder.ServiceCollection;

            serviceCollection.TryAddSingleton<IClaimShaperCatalog, DefaultClaimShaperCatalog>();
            serviceCollection.TryAddEnumerableSingleton<IHostedService, ClaimShaperCatalogWarmup>();
            serviceCollection.TryAddSingleton<AuthenticationMetrics>();
            serviceCollection.TryAddSingleton<ClaimShapingRunner>();
            serviceCollection.TryAddEnumerableSingleton<
                ICollectionDataSource<SettingDescriptor>,
                ClaimShapingSettingDescriptorDataSource
            >();
            serviceCollection.TryAddEnumerableSingleton<
                IClientCoherenceRule,
                ClaimShaperSelectionCoherenceRule
            >();

            serviceCollection.TryAddEnumerableSingleton<
                ICommandHandler<GetAccessTokenPayloadClaimsCommand>,
                ShapeAccessTokenClaimsHandler
            >();

            serviceCollection.TryAddEnumerableSingleton<
                ICommandHandler<GetIdTokenPayloadClaimsCommand>,
                ShapeIdTokenClaimsHandler
            >();

            serviceCollection.TryAddEnumerableSingleton<
                ICommandHandler<GetUserInfoClaimsCommand>,
                ClaimShapingUserInfoHandler
            >();

            serviceCollection.TryAddEnumerableSingleton<
                IOpenIdExceptionTranslator,
                ClaimShapingExceptionTranslator
            >();

            return builder;
        }
    }
}
