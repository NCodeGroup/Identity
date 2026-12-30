// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Net;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NCode.Identity.AspNetCore;
using NCode.Identity.Bff.Auditing;
using NCode.Identity.Bff.Authentication;
using NCode.Identity.Bff.Cookies;
using NCode.Identity.Bff.Diagnostics;
using NCode.Identity.Bff.Endpoints;
using NCode.Identity.Bff.Frontends;
using NCode.Identity.Bff.Hosting;
using NCode.Identity.Bff.Hubs;
using NCode.Identity.Bff.Login;
using NCode.Identity.Bff.Logout;
using NCode.Identity.Bff.Options;
using NCode.Identity.Bff.RateLimiting;
using NCode.Identity.Bff.RemoteApis;
using NCode.Identity.Bff.Sessions;
using NCode.Identity.Bff.Tokens;
using NCode.Identity.Events;
using NCode.Identity.OpenId.Client;
using NCode.Identity.RateLimiting;
using NCode.LiveCollections;
using NCode.Registration;
using Yarp.ReverseProxy.Forwarder;

namespace NCode.Identity.Bff;

/// <summary>
/// Provides extension methods for <see cref="IServiceBuilder{T}"/> to register the backend-for-frontend (BFF) library.
/// </summary>
[PublicAPI]
public static class DefaultRegistration
{
    /// <param name="builder">The <see cref="IServiceBuilder{T}"/> to configure services for
    /// <see cref="OpenIdClientLibrary"/>.</param>
    extension(IServiceBuilder<OpenIdClientLibrary> builder)
    {
        /// <summary>
        /// Registers the BFF library: its options, the frontends (the selection rules, the frontend-set checks, the
        /// catalog and the routing policy that keeps a request's endpoints to its frontend), the session store and
        /// manager, the retirement of the sessions of removed frontends, the audit recorder, the cookie writer, and the
        /// <c>bff</c> rate-limit surface with its <c>bff_address</c> and <c>bff_user</c> limits, layered on the
        /// <see cref="OpenIdClientLibrary"/>. The composition root registers NCode.Coordination
        /// (<c>AddIdentityCoordination</c>), whose records hold the sessions, the login transactions and their indexes,
        /// whose transactions write a session and its index entries together, whose leases fence the refresh of a
        /// session's tokens and guard the retirement of a removed frontend's sessions, and whose counters count the
        /// rate limits.
        /// </summary>
        /// <param name="events">The <see cref="IServiceBuilder{T}"/> for <see cref="EventsLibrary"/> that proves the
        /// event services are registered.</param>
        /// <param name="rateLimiting">The <see cref="IServiceBuilder{T}"/> for <see cref="RateLimitingLibrary"/> that
        /// proves the request rate limiter, the rate-limit gate and the host scope are registered.</param>
        /// <returns>The <see cref="IServiceBuilder{T}"/> so that additional calls can be chained.</returns>
        public IServiceBuilder<BffLibrary> AddBffLibrary(
            IServiceBuilder<EventsLibrary> events,
            IServiceBuilder<RateLimitingLibrary> rateLimiting
        )
        {
            ArgumentNullException.ThrowIfNull(builder);
            ArgumentNullException.ThrowIfNull(events);
            ArgumentNullException.ThrowIfNull(rateLimiting);

            var serviceCollection = builder.ServiceCollection;

            var newBuilder = builder.NewBuilder<BffLibrary>();

            serviceCollection.TryAddSingleton(TimeProvider.System);
            serviceCollection.AddHttpContextAccessor();

            // The strict posture holds unless the host's configuration turns the local development switch on.
            var localDevelopmentMode = new LocalDevelopmentMode(false);
            serviceCollection.TryAddSingleton(localDevelopmentMode);
            serviceCollection.AddOptions<BffOptions>().ValidateOnStart();
            serviceCollection.AddOptionsValidator<BffOptions, BffOptionsValidator>();

            serviceCollection.AddAntiforgery(options =>
            {
                options.Cookie.Name = BffDefaults.AntiforgeryCookieName;
                options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                options.Cookie.Path = "/";
                options.Cookie.SameSite = SameSiteMode.Strict;
                options.Cookie.HttpOnly = true;
            });
            serviceCollection.AddOptions<AntiforgeryOptions>().ValidateOnStart();
            serviceCollection.AddOptionsValidator<
                AntiforgeryOptions,
                BffAntiforgeryCookieValidator
            >();

            // The BFF's instruments are created through the IMeterFactory (ADR-1197).
            serviceCollection.AddMetrics();
            serviceCollection.TryAddSingleton<BffMetrics>();

            serviceCollection.AddRouting();
            serviceCollection.TryAddEnumerableSingleton<
                IBffFrontendSelector,
                HostBffFrontendSelector
            >();
            serviceCollection.TryAddEnumerableSingleton<
                IBffFrontendSelector,
                PathBffFrontendSelector
            >();
            serviceCollection.TryAddSingleton<BffFrontendCatalog>();
            serviceCollection.TryAddSingleton<IBffOptionsAccessor>(serviceProvider =>
                serviceProvider.GetRequiredService<BffFrontendCatalog>()
            );
            serviceCollection.TryAddEnumerableSingleton<
                IBffFrontendSetCheck,
                BffClientAuthenticationCheck
            >();
            serviceCollection.TryAddEnumerableSingleton<IBffFrontendSetCheck, BffKeyRingCheck>();
            serviceCollection.TryAddEnumerableSingleton<MatcherPolicy, BffFrontendMatcherPolicy>();

            serviceCollection.TryAddSingleton<IBffSessionStore, DefaultBffSessionStore>();
            serviceCollection.TryAddSingleton<BffInstrumentedSessionStore>();
            serviceCollection.TryAddSingleton<BffSessionRetirement>();
            serviceCollection.TryAddSingleton<IBffSessionManager, DefaultBffSessionManager>();
            serviceCollection.TryAddSingleton<IBffAuditRecorder, DefaultBffAuditRecorder>();
            serviceCollection.TryAddSingleton<BffCookies>();
            serviceCollection.TryAddSingleton<BffPageReload>();
            serviceCollection.TryAddSingleton<BffSessionResolver>();
            serviceCollection.TryAddSingleton<BffConnectionSessions>();
            serviceCollection.TryAddSingleton<
                IBffConnectionRevalidator,
                DefaultBffConnectionRevalidator
            >();
            serviceCollection.TryAddSingleton<
                IBffConnectionSessionAccessor,
                DefaultBffConnectionSessionAccessor
            >();
            serviceCollection.TryAddSingleton<BffHubFilter>();
            serviceCollection.Configure<HubOptions>(options => options.AddFilter<BffHubFilter>());
            serviceCollection.TryAddSingleton<BffLoginTransactionService>();
            serviceCollection.TryAddSingleton<BffLoginHandler>();
            serviceCollection.TryAddSingleton<BffCallbackHandler>();
            serviceCollection.TryAddSingleton<
                IBffUserDocumentFactory,
                DefaultBffUserDocumentFactory
            >();
            serviceCollection.TryAddSingleton<BffUserHandler>();
            serviceCollection.TryAddSingleton<BffLogoutService>();
            serviceCollection.TryAddSingleton<BffLogoutHandler>();
            serviceCollection.TryAddSingleton<BffBackChannelLogoutHandler>();
            serviceCollection.TryAddSingleton<BffJwksHandler>();

            serviceCollection.TryAddSingleton<BffRefreshLocks>();
            serviceCollection.TryAddSingleton<BffRefreshLeases>();
            serviceCollection.TryAddSingleton<BffTokenContexts>();
            serviceCollection.TryAddSingleton<IBffUserTokenService, DefaultBffUserTokenService>();
            serviceCollection.TryAddSingleton<BffGrantClient>();
            serviceCollection.TryAddSingleton<
                IBffClientTokenService,
                DefaultBffClientTokenService
            >();
            serviceCollection.TryAddSingleton<
                IBffExchangeTokenService,
                DefaultBffExchangeTokenService
            >();
            serviceCollection.TryAddEnumerableSingleton<
                IBffTokenRequirement,
                BffUserTokenRequirement
            >();
            serviceCollection.TryAddEnumerableSingleton<
                IBffTokenRequirement,
                BffClientTokenRequirement
            >();
            serviceCollection.TryAddEnumerableSingleton<
                IBffTokenRequirement,
                BffUserOrClientTokenRequirement
            >();
            serviceCollection.TryAddEnumerableSingleton<
                IBffTokenRequirement,
                BffExchangeTokenRequirement
            >();
            serviceCollection.TryAddEnumerableSingleton<
                IBffTokenRequirement,
                BffNoneTokenRequirement
            >();
            serviceCollection.TryAddSingleton<IBffTokenAccessor, DefaultBffTokenAccessor>();

            serviceCollection.AddHttpForwarder();
            serviceCollection.TryAddSingleton<BffRemoteApiInvokerFactory>();
            // The forwarder logs its own requests; the factory's loggers would log each forwarded URI, query included.
            serviceCollection
                .AddHttpClient(BffDefaults.RemoteApiHttpClientName)
                .ConfigurePrimaryHttpMessageHandler(static () =>
                    new SocketsHttpHandler
                    {
                        AllowAutoRedirect = false,
                        UseCookies = false,
                        UseProxy = false,
                        AutomaticDecompression = DecompressionMethods.None,
                        ConnectTimeout = TimeSpan.FromSeconds(15),
                        EnableMultipleHttp2Connections = true,
                        // Replaces the trace headers that the browser sent with the BFF's own, rather than adding a
                        // second set.
                        ActivityHeadersPropagator = new ReverseProxyPropagator(
                            DistributedContextPropagator.Current
                        ),
                    }
                )
                .RemoveAllLoggers();
            serviceCollection.TryAddSingleton<BffRemoteApiRegistry>();
            serviceCollection.TryAddSingleton<BffRemoteApiHandler>();

            serviceCollection
                .AddAuthentication()
                .AddScheme<AuthenticationSchemeOptions, BffAuthenticationHandler>(
                    BffDefaults.AuthenticationScheme,
                    null,
                    null
                );
            serviceCollection.PostConfigure<AuthenticationOptions>(o =>
                o.DefaultScheme ??= BffDefaults.AuthenticationScheme
            );
            serviceCollection.AddAuthorization();

            // The bff surface counts every BFF endpoint's requests in the host scope, and the bff-backchannel-logout
            // surface the back-channel logout endpoint's (ADR-1246).
            serviceCollection.TryAddEnumerableSingleton<IRateLimitSurface, BffRateLimitSurface>();
            serviceCollection.TryAddEnumerableSingleton<
                IRateLimitSurface,
                BffBackChannelLogoutRateLimitSurface
            >();
            var bffHostSurface = new HostRateLimitSurface { Name = BffRateLimits.Surface };
            serviceCollection.AddSingleton(bffHostSurface);
            var backChannelLogoutHostSurface = new HostRateLimitSurface
            {
                Name = BffRateLimits.BackChannelLogoutSurface,
            };
            serviceCollection.AddSingleton(backChannelLogoutHostSurface);
            serviceCollection.TryAddEnumerableSingleton<
                ICollectionDataSource<RateLimitDescriptor>,
                BffRateLimitDescriptorDataSource
            >();

            serviceCollection.AddHostedService<BffStartupCheck>();
            serviceCollection.AddHostedService<BffEndpointStartupCheck>();
            serviceCollection.AddHostedService<BffSessionRetirementService>();

            return newBuilder;
        }
    }
}
