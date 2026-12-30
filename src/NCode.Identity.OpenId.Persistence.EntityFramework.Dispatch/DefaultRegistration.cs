// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NCode.Identity.Dispatch;
using NCode.Identity.OpenId.Persistence.EntityFramework.Dispatch.Stores;
using NCode.Identity.Persistence;
using NCode.Registration;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Dispatch;

/// <summary>
/// Provides extension methods to register the Entity Framework dispatch schema slice.
/// </summary>
// See ADR-1558.
[PublicAPI]
public static class DefaultRegistration
{
    /// <param name="builder">The builder proving the store-manager framework (<c>AddEntityFrameworkCorePersistence</c>)
    /// is registered.</param>
    extension(IServiceBuilder<StoreManagerLibrary> builder)
    {
        /// <summary>
        /// Registers the Entity Framework <see cref="IDispatchJobStore"/>, which writes each dispatched job as a row of
        /// the <c>DispatchJobs</c> table and claims due rows with the PostgreSQL claim statement, the interceptor that
        /// tells the drainers when a save committed jobs, and the model contributor that adds the job entity to the
        /// shared <c>OpenIdDbContext</c>. The receiver proves the Entity Framework persistence framework is registered.
        /// </summary>
        /// <returns>The <see cref="IServiceBuilder{T}"/> that was passed in, for chaining.</returns>
        public IServiceBuilder<StoreManagerLibrary> AddDispatchEntityFramework()
        {
            var serviceCollection = builder.ServiceCollection;

            serviceCollection.TryAddEnumerableSingleton<
                IOpenIdModelContributor,
                DispatchModelContributor
            >();
            serviceCollection.AddStore<OpenIdDbContext, IDispatchJobStore, DispatchJobStore>();

            // After a save that inserted jobs commits, the interceptor tells the drainers through the registered
            // IDispatchCoordinator, and tells nobody when none is registered.
            serviceCollection.TryAddSingleton(TimeProvider.System);
            serviceCollection.TryAddEnumerableSingleton<
                IOpenIdSaveChangesInterceptor,
                DispatchWakeInterceptor
            >();

            return builder;
        }
    }
}
