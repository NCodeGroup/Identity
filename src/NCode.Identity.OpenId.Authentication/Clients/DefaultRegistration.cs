// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection.Extensions;
using NCode.Identity.OpenId.Authentication.Clients.Coherence;
using NCode.Identity.OpenId.Authentication.Clients.Handlers;
using NCode.Identity.OpenId.Teams;
using NCode.Identity.Settings;
using NCode.LiveCollections;
using NCode.Mediator;
using NCode.Registration;

namespace NCode.Identity.OpenId.Authentication.Clients;

/// <summary>
/// Provides extension methods to configure services and handlers for OpenId Client services.
/// </summary>
internal static class DefaultRegistration
{
    /// <param name="builder">The <see cref="IServiceBuilder"/> to configure services for
    /// <see cref="OpenIdAuthenticationLibrary"/>.</param>
    extension(IServiceBuilder<OpenIdAuthenticationLibrary> builder)
    {
        /// <summary>
        /// Configures services and handlers for OpenId Client services.
        /// </summary>
        /// <returns>The <see cref="IServiceBuilder{T}"/> instance for method chaining.</returns>
        public IServiceBuilder<OpenIdAuthenticationLibrary> AddClientServices()
        {
            var serviceCollection = builder.ServiceCollection;

            serviceCollection.TryAddSingleton<IOpenIdClientFactory, DefaultOpenIdClientFactory>();

            serviceCollection.TryAddSingleton<IOpenIdClientResolver, DefaultOpenIdClientResolver>();

            serviceCollection.TryAddSingleton<IClientKeyImporter, DefaultClientKeyImporter>();

            serviceCollection.TryAddSingleton<IClientSecretIssuer, DefaultClientSecretIssuer>();

            serviceCollection.TryAddSingleton<IClientKeyResolver, DefaultClientKeyResolver>();

            serviceCollection.TryAddSingleton<
                IClientJwtCredentialSelector,
                DefaultClientJwtCredentialSelector
            >();

            serviceCollection.TryAddSingleton<
                IClientAuthenticationService,
                DefaultClientAuthenticationService
            >();

            // Failed client authentications are limited per remote address before any credential is verified, in the
            // shared counter set the composition root registers (ADR-1399).
            serviceCollection.TryAddSingleton(TimeProvider.System);
            serviceCollection.TryAddSingleton<
                IClientAuthenticationAttemptLimiter,
                DefaultClientAuthenticationAttemptLimiter
            >();
            serviceCollection.TryAddEnumerableSingleton<
                ICollectionDataSource<SettingDescriptor>,
                DefaultClientAuthenticationAttemptSettingDescriptorDataSource
            >();

            // Each client-authentication handler below has a descriptor of the same name, so the methods are named
            // without constructing a handler (ADR-1145).
            serviceCollection.TryAddEnumerableSingleton<
                ICollectionDataSource<ClientAuthenticationMethodDescriptor>,
                DefaultClientAuthenticationMethodDataSource
            >();

            serviceCollection.TryAddSingleton<
                IClientAuthenticationMethodCatalog,
                DefaultClientAuthenticationMethodCatalog
            >();

            serviceCollection.TryAddEnumerableSingleton<
                IClientAuthenticationHandler,
                ClientSecretBasicClientAuthenticationHandler
            >();

            serviceCollection.TryAddEnumerableSingleton<
                IClientAuthenticationHandler,
                ClientSecretPostClientAuthenticationHandler
            >();

            serviceCollection.TryAddEnumerableSingleton<
                IClientAuthenticationHandler,
                PrivateKeyJwtClientAuthenticationHandler
            >();

            serviceCollection.TryAddEnumerableSingleton<
                IClientAuthenticationHandler,
                ClientSecretJwtClientAuthenticationHandler
            >();

            serviceCollection.TryAddEnumerableSingleton<
                IClientAuthenticationHandler,
                TlsClientAuthClientAuthenticationHandler
            >();

            serviceCollection.TryAddEnumerableSingleton<
                IClientAuthenticationHandler,
                SelfSignedTlsClientAuthClientAuthenticationHandler
            >();

            serviceCollection.TryAddEnumerableSingleton<
                IClientAuthenticationHandler,
                NoneClientAuthenticationHandler
            >();

            serviceCollection.TryAddSingleton<
                IClientCoherenceValidator,
                DefaultClientCoherenceValidator
            >();

            serviceCollection.TryAddSingleton<
                IClientCoherenceReporter,
                DefaultClientCoherenceReporter
            >();

            // The validator runs every registered rule, so a package adds a coherence rule the same way: one
            // TryAddEnumerable registration of its IClientCoherenceRule (ADR-1206).
            serviceCollection.TryAddEnumerableSingleton<
                IClientCoherenceRule,
                ResponseAlgorithmCoherenceRule
            >();

            serviceCollection.TryAddEnumerableSingleton<
                IClientCoherenceRule,
                RedirectUriKindCoherenceRule
            >();

            serviceCollection.TryAddEnumerableSingleton<
                IClientCoherenceRule,
                TokenEndpointAuthMethodCoherenceRule
            >();

            serviceCollection.TryAddEnumerableSingleton<
                IClientCoherenceRule,
                CertificateBoundAccessTokenCoherenceRule
            >();

            serviceCollection.TryAddEnumerableSingleton<
                IClientCoherenceRule,
                DPoPBoundAccessTokenCoherenceRule
            >();

            serviceCollection.TryAddEnumerableSingleton<
                IClientCoherenceRule,
                RegisteredValueCoherenceRule
            >();

            serviceCollection.TryAddEnumerableSingleton<
                IClientCoherenceRule,
                ClientSecretKeyCoherenceRule
            >();

            serviceCollection.TryAddEnumerableSingleton<
                IClientCoherenceRule,
                IdTokenEncryptionCoherenceRule
            >();

            serviceCollection.TryAddEnumerableSingleton<
                IClientCoherenceRule,
                LogoutChannelCoherenceRule
            >();

            serviceCollection.TryAddEnumerableSingleton<
                IClientCoherenceRule,
                BackchannelTokenDeliveryCoherenceRule
            >();

            serviceCollection.TryAddEnumerableSingleton<
                IClientCoherenceRule,
                RefreshTokenRotationRetryCoherenceRule
            >();

            // A change of a team's effective settings that is not a write is reported client by client (ADR-1412).
            serviceCollection.TryAddEnumerableSingleton<
                ICommandHandler<ReconcileTeamSettingsCommand>,
                ClientCoherenceReportHandler
            >();

            return builder;
        }
    }
}
