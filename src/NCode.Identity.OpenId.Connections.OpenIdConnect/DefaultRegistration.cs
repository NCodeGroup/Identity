// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NCode.Identity.OpenId.Authentication.OutboundHttp;
using NCode.Identity.OpenId.Client;
using NCode.Registration;

namespace NCode.Identity.OpenId.Connections.OpenIdConnect;

/// <summary>
/// Provides opt-in extension methods for the <see cref="OpenIdClientLibrary"/> builder to register the <c>oidc</c>
/// connection strategy.
/// </summary>
// See ADR-1562 and ADR-1563.
[PublicAPI]
public static class DefaultRegistration
{
    /// <param name="builder">The OpenID client-library builder.</param>
    extension(IServiceBuilder<OpenIdClientLibrary> builder)
    {
        /// <summary>
        /// Registers the <c>oidc</c> connection strategy and connects the <c>upstream</c> transport of the protocol
        /// client through the outbound forgery guard, which refuses loopback and private addresses, without following
        /// redirects.
        /// </summary>
        /// <returns>The <see cref="IServiceBuilder{T}"/> of <see cref="OpenIdConnectConnectionLibrary"/> so that calls
        /// can be chained.</returns>
        [PublicAPI]
        public IServiceBuilder<OpenIdConnectConnectionLibrary> AddOpenIdConnectConnections()
        {
            ArgumentNullException.ThrowIfNull(builder);

            var serviceCollection = builder.ServiceCollection;

            serviceCollection.TryAddSingleton<OpenIdConnectProvider>();
            serviceCollection.TryAddEnumerableSingleton<
                IConnectionStrategy,
                OpenIdConnectConnectionStrategy
            >();

            serviceCollection
                .AddHttpClient(OpenIdClientDefaults.UpstreamHttpClientName)
                .ConfigurePrimaryHttpMessageHandler(serviceProvider => new SocketsHttpHandler
                {
                    AllowAutoRedirect = false,
                    UseCookies = false,
                    ConnectCallback = serviceProvider
                        .GetRequiredService<IOutboundHttpForgeryGuard>()
                        .ConnectAsync,
                    AutomaticDecompression = DecompressionMethods.All,
                });

            return builder.NewBuilder<OpenIdConnectConnectionLibrary>();
        }
    }
}
