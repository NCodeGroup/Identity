// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NCode.Identity.Dispatch;
using NCode.Mediator;
using NCode.Registration;

namespace NCode.Identity.OpenId.Authentication.Sessions;

/// <summary>
/// Provides extension methods to configure the end-user session, session-termination, and logout services.
/// </summary>
internal static class DefaultRegistration
{
    /// <param name="builder">The <see cref="IServiceBuilder"/> to configure services for
    /// <see cref="OpenIdAuthenticationLibrary"/>.</param>
    extension(IServiceBuilder<OpenIdAuthenticationLibrary> builder)
    {
        /// <summary>
        /// Configures the session service, its eviction policy and termination handlers, the session-state service,
        /// front- and back-channel logout delivery, and the hosted service that terminates the sessions that ended
        /// while no request used them.
        /// </summary>
        /// <returns>The <see cref="IServiceBuilder{T}"/> instance for method chaining.</returns>
        public IServiceBuilder<OpenIdAuthenticationLibrary> AddSessionServices()
        {
            var serviceCollection = builder.ServiceCollection;

            serviceCollection.TryAddSingleton<ISessionService, DefaultSessionService>();
            serviceCollection.TryAddSingleton<
                ISessionEvictionPolicy,
                DefaultOldestFirstSessionEvictionPolicy
            >();

            // OnSessionTerminatedCommand is the session-termination side-effect extension point: applications add
            // handlers (for example, front-channel logout or custom auditing) alongside these defaults, ordered by
            // mediator priority.
            serviceCollection.TryAddEnumerableSingleton<
                ICommandHandler<OnSessionTerminatedCommand>,
                DefaultRevokeGrantsOnSessionTerminatedHandler
            >();
            serviceCollection.TryAddEnumerableSingleton<
                ICommandHandler<OnSessionTerminatedCommand>,
                DefaultBackChannelLogoutOnSessionTerminatedHandler
            >();
            serviceCollection.TryAddEnumerableSingleton<
                ICommandHandler<OnSessionTerminatedCommand>,
                DefaultAuditSessionTerminatedHandler
            >();

            serviceCollection.TryAddSingleton<ISessionStateService, DefaultSessionStateService>();
            serviceCollection.TryAddSingleton<
                IFrontChannelLogoutService,
                DefaultFrontChannelLogoutService
            >();
            serviceCollection.TryAddSingleton<
                IBackChannelLogoutNotifier,
                DefaultBackChannelLogoutNotifier
            >();

            // Back-channel logout delivery runs as a retryable dispatch job of its own kind; the handler performs the
            // POST.
            serviceCollection.AddDispatchJobHandler<
                BackChannelLogoutDeliveryJob,
                BackChannelLogoutDeliveryJobHandler
            >("back-channel-logout-delivery");

            // A session that ends while no request uses it is terminated in the background, once (ADR-1223).
            serviceCollection.AddOptions<EndedSessionTerminationOptions>().ValidateOnStart();
            serviceCollection.AddOptionsValidator<
                EndedSessionTerminationOptions,
                EndedSessionTerminationOptionsValidator
            >();
            serviceCollection.TryAddSingleton(TimeProvider.System);
            serviceCollection.AddHostedService<EndedSessionTerminationService>();

            return builder;
        }
    }
}
