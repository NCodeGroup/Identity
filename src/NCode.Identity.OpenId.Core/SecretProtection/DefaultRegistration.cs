// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NCode.Identity.Dispatch;
using NCode.Identity.OpenId.Coordination;
using NCode.Identity.OpenId.Dispatch;
using NCode.Identity.OpenId.Exceptions;
using NCode.Identity.Secrets.Persistence.Protection;
using NCode.Registration;

namespace NCode.Identity.OpenId.SecretProtection;

/// <summary>
/// Provides extension methods to configure the services that find the values master keys protect.
/// </summary>
internal static class DefaultRegistration
{
    /// <param name="builder">The <see cref="IServiceBuilder"/> to configure services for
    /// <see cref="OpenIdCoreLibrary"/>.</param>
    extension(IServiceBuilder<OpenIdCoreLibrary> builder)
    {
        /// <summary>
        /// Registers the sources of the protected values the family stores (stored secrets, grant and job payloads and
        /// audit-stream signing secrets), the announcement of master key and owner root key changes, the job that
        /// rewraps the values of retired keys, the policy that keeps the control-plane tenant under the deployment's
        /// root key, the resolver that names a tenant's team chain as the ancestors whose root keys can wrap its master
        /// keys, the services that maintain master keys and validate the root keys that owners bring, and the job and
        /// the service that sweep the remote keys that no stored secret names. The team-chain resolver is the
        /// registered <see cref="ISecretOwnerParentResolver"/>, in place of the secret persistence library's default,
        /// so a host registers its own resolver after this call, with <c>AddSingleton</c> or <c>Replace</c>.
        /// </summary>
        /// <returns>The <see cref="IServiceBuilder{T}"/> instance for method chaining.</returns>
        public IServiceBuilder<OpenIdCoreLibrary> AddSecretProtectionServices()
        {
            var serviceCollection = builder.ServiceCollection;

            serviceCollection.TryAddEnumerableSingleton<
                IProtectedValueSource,
                PersistedSecretValueSource
            >();
            serviceCollection.TryAddEnumerableSingleton<
                IProtectedValueSource,
                GrantPayloadValueSource
            >();
            serviceCollection.TryAddEnumerableSingleton<
                IProtectedValueSource,
                AuditStreamSigningSecretValueSource
            >();
            serviceCollection.TryAddEnumerableSingleton<
                IProtectedValueSource,
                DispatchPayloadValueSource
            >();

            serviceCollection.TryAddEnumerableSingleton<
                IMasterKeyChangeObserver,
                MasterKeyChangeAnnouncer
            >();
            serviceCollection.TryAddEnumerableSingleton<
                IMasterKeyRotationParticipant,
                MasterKeyChangeAnnouncer
            >();
            serviceCollection.TryAddEnumerableSingleton<
                IChangeNotificationHandler,
                MasterKeyChangeNotificationHandler
            >();
            serviceCollection.AddDispatchJobHandler<MasterKeyRewrapJob, MasterKeyRewrapJobHandler>(
                "master-key-rewrap"
            );

            serviceCollection.TryAddEnumerableSingleton<
                IOwnerRootKeyChangeObserver,
                OwnerRootKeyChangeAnnouncer
            >();

            serviceCollection.TryAddEnumerableSingleton<
                IOwnerRootKeyPolicy,
                ControlPlaneTenantRootKeyPolicy
            >();

            serviceCollection.TryAddEnumerableSingleton<
                IOpenIdExceptionTranslator,
                OwnerRootKeyUnavailableExceptionTranslator
            >();

            serviceCollection.AddDispatchJobHandler<RemoteKeySweepJob, RemoteKeySweepJobHandler>(
                "remote-key-sweep"
            );

            // The outbox dispatcher protects each job's payload under its owner's master key and runs it under its
            // tenant's scope (ADR-1558).
            serviceCollection.TryAddSingleton<
                IDispatchPayloadProtector,
                DefaultDispatchPayloadProtector
            >();
            serviceCollection.TryAddSingleton<
                IDispatchJobOwnerContext,
                DefaultDispatchJobOwnerContext
            >();

            // The secret persistence library registers its default resolver with TryAdd, so Replace makes the team
            // chain win whichever registration runs first; TryAdd here would keep the library default, which
            // AddIdentityServer registers first. A host registers its own resolver after AddIdentityServer().
            var teamChainParentResolver = ServiceDescriptor.Singleton<
                ISecretOwnerParentResolver,
                TeamChainSecretOwnerParentResolver
            >();
            serviceCollection.Replace(teamChainParentResolver);

            serviceCollection.AddHostedService<MasterKeyMaintenanceService>();
            serviceCollection.AddHostedService<OwnerRootKeyValidationService>();
            serviceCollection.AddHostedService<RemoteKeySweepService>();

            return builder;
        }
    }
}
