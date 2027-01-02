// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;
using NCode.Identity.OpenId.Client.Authentication;
using NCode.Identity.OpenId.Client.Authorization;
using NCode.Identity.OpenId.Client.Discovery;
using NCode.Identity.OpenId.Client.Http;
using NCode.Identity.OpenId.Client.Keys;
using NCode.Identity.OpenId.Client.Metrics;
using NCode.Identity.OpenId.Client.MutualTls;
using NCode.Identity.OpenId.Client.Options;
using NCode.Identity.OpenId.Client.ProofOfPossession;
using NCode.Identity.OpenId.Client.Tokens;
using NCode.Identity.OpenId.Client.UserInfo;
using NCode.Jose.DPoP.Http.Nonces;
using NCode.Jwt;
using NCode.Registration;

namespace NCode.Identity.OpenId.Client;

/// <summary>
/// Provides extension methods for <see cref="IServiceBuilder{T}"/> to register the OpenID client library.
/// </summary>
[PublicAPI]
public static class DefaultRegistration
{
    /// <param name="builder">
    /// The <see cref="IServiceBuilder{T}"/> to configure services for <see cref="JwtLibrary"/>.
    /// </param>
    extension(IServiceBuilder<JwtLibrary> builder)
    {
        /// <summary>
        /// Registers the OpenID client library: provider metadata and key set resolution, client authentication
        /// (including mutual-TLS), the authorization request client (with PAR), the token and token revocation clients,
        /// DPoP proofs and nonces, and ID-token and logout-token validation, and validation of another issuer's access
        /// tokens, layered on the <see cref="JwtLibrary"/>. Every HTTP call is bounded by a total and a per-attempt
        /// timeout with bounded retries of safe requests. Logout-token validation looks each token's <c>jti</c> up, and
        /// <c>TryRecordHandledAsync</c> records it, in a record of NCode.Coordination's <c>IRecordService</c>, which
        /// the composition root registers with the <c>CoordinationHostOptions</c> that name its cluster
        /// (<c>AddIdentityCoordination</c> in a host).
        /// </summary>
        /// <returns>The <see cref="IServiceBuilder{T}"/> so that additional calls can be chained.</returns>
        public IServiceBuilder<OpenIdClientLibrary> AddOpenIdClientLibrary()
        {
            ArgumentNullException.ThrowIfNull(builder);

            var serviceCollection = builder.ServiceCollection;

            var newBuilder = builder.NewBuilder<OpenIdClientLibrary>();

            serviceCollection.TryAddSingleton(TimeProvider.System);

            serviceCollection.AddOptions<OpenIdClientOptions>().ValidateOnStart();
            serviceCollection.AddOptionsValidator<
                OpenIdClientOptions,
                OpenIdClientOptionsValidator
            >();

            // The pipelines count their retries and timeouts on the package's meter (ADR-1197).
            serviceCollection.AddMetrics();
            serviceCollection.TryAddSingleton<ProviderMetrics>();

            // Every HTTP call is bounded by the resilience pipeline, so the client's own timeout is switched off; the
            // default of 100 seconds would silently cut a longer TotalTimeout. See ADR-1336.
            serviceCollection.TryAddSingleton<ProviderResiliencePipelines>();
            serviceCollection
                .AddHttpClient(OpenIdClientDefaults.HttpClientName)
                .ConfigureHttpClient(static client => client.Timeout = Timeout.InfiniteTimeSpan)
                .ConfigurePrimaryHttpMessageHandler(static () =>
                    new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false }
                )
                .AddHttpMessageHandler(static serviceProvider =>
                {
                    var pipelines =
                        serviceProvider.GetRequiredService<ProviderResiliencePipelines>();
                    return new ProviderResilienceHandler(pipelines, OpenIdClientTransports.Host);
                });

            // The upstream client reaches a tenant's connections; its primary handler refuses every connection until
            // the package that guards outbound connections replaces it.
            serviceCollection
                .AddHttpClient(OpenIdClientDefaults.UpstreamHttpClientName)
                .ConfigureHttpClient(static client => client.Timeout = Timeout.InfiniteTimeSpan)
                .ConfigurePrimaryHttpMessageHandler(static () =>
                    new SocketsHttpHandler
                    {
                        AllowAutoRedirect = false,
                        UseCookies = false,
                        ConnectCallback = static (_, _) =>
                        {
                            var exception = new InvalidOperationException(
                                "The upstream transport has no outbound guard; register one, as AddOpenIdConnectConnections does."
                            );
                            return ValueTask.FromException<Stream>(exception);
                        },
                    }
                )
                .AddHttpMessageHandler(static serviceProvider =>
                {
                    var pipelines =
                        serviceProvider.GetRequiredService<ProviderResiliencePipelines>();
                    return new ProviderResilienceHandler(
                        pipelines,
                        OpenIdClientTransports.Upstream
                    );
                });

            serviceCollection.TryAddSingleton<ClientCertificateProvider>();
            serviceCollection.TryAddEnumerableSingleton<
                IConfigureOptions<HttpClientFactoryOptions>,
                MutualTlsHttpClientOptionsSetup
            >();

            serviceCollection.TryAddSingleton<ProviderHttpClient>();
            serviceCollection.TryAddSingleton<ProviderKeySetImporter>();
            serviceCollection.TryAddSingleton<ClientRequestSender>();
            serviceCollection.TryAddSingleton<DPoPNonceStore>();
            serviceCollection.TryAddSingleton<DPoPKeyResolver>();

            serviceCollection.TryAddSingleton<
                IProviderMetadataResolver,
                DefaultProviderMetadataResolver
            >();
            serviceCollection.TryAddSingleton<
                IProviderKeySetResolver,
                DefaultProviderKeySetResolver
            >();
            serviceCollection.TryAddSingleton<
                IClientKeyRingProvider,
                DefaultClientKeyRingProvider
            >();
            serviceCollection.TryAddSingleton<
                IAuthorizationRequestClient,
                DefaultAuthorizationRequestClient
            >();
            serviceCollection.TryAddSingleton<ITokenClient, DefaultTokenClient>();
            serviceCollection.TryAddSingleton<IUserInfoClient, DefaultUserInfoClient>();
            serviceCollection.TryAddSingleton<IDPoPProofFactory, DefaultDPoPProofFactory>();
            serviceCollection.TryAddSingleton<
                ITokenRevocationClient,
                DefaultTokenRevocationClient
            >();
            serviceCollection.TryAddSingleton<ProviderJwtValidator>();
            serviceCollection.TryAddSingleton<IIdTokenValidator, DefaultIdTokenValidator>();
            serviceCollection.TryAddSingleton<ILogoutTokenValidator, DefaultLogoutTokenValidator>();
            serviceCollection.TryAddSingleton<
                IIssuerAccessTokenValidator,
                DefaultIssuerAccessTokenValidator
            >();

            serviceCollection.TryAddEnumerableSingleton<
                IClientAuthenticator,
                ClientSecretBasicClientAuthenticator
            >();
            serviceCollection.TryAddEnumerableSingleton<
                IClientAuthenticator,
                ClientSecretPostClientAuthenticator
            >();
            serviceCollection.TryAddEnumerableSingleton<
                IClientAuthenticator,
                PrivateKeyJwtClientAuthenticator
            >();
            serviceCollection.TryAddEnumerableSingleton<
                IClientAuthenticator,
                TlsClientAuthClientAuthenticator
            >();
            serviceCollection.TryAddEnumerableSingleton<
                IClientAuthenticator,
                SelfSignedTlsClientAuthClientAuthenticator
            >();

            return newBuilder;
        }
    }
}
