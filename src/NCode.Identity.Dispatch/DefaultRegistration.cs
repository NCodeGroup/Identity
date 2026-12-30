// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NCode.Identity.Dispatch.InProcess;
using NCode.Identity.Dispatch.Outbox;
using NCode.Registration;

namespace NCode.Identity.Dispatch;

/// <summary>
/// Provides extension methods for <see cref="IServiceCollection"/> to register the background job-dispatch library.
/// </summary>
[PublicAPI]
public static class DefaultRegistration
{
    /// <param name="serviceCollection">The <see cref="IServiceCollection"/> to add services to.</param>
    extension(IServiceCollection serviceCollection)
    {
        /// <summary>
        /// Mints the <see cref="DispatchLibrary"/> marker that the dispatch opt-ins require, and registers the
        /// <see cref="IDispatchJobKindRegistry"/> that finds the kinds <c>AddDispatchJobHandler</c> registers. It
        /// registers no dispatcher adapter by itself; call <c>AddInProcessJobDispatcher</c> for the built-in in-process
        /// adapter, or register a custom <see cref="IJobDispatcher"/> for a durable or distributed backend.
        /// </summary>
        /// <returns>The <see cref="IServiceBuilder{T}"/> for the dispatch library so that calls can be
        /// chained.</returns>
        [PublicAPI]
        public IServiceBuilder<DispatchLibrary> AddDispatchServices()
        {
            ArgumentNullException.ThrowIfNull(serviceCollection);

            serviceCollection.TryAddSingleton<
                IDispatchJobKindRegistry,
                DefaultDispatchJobKindRegistry
            >();

            return serviceCollection.NewBuilder<DispatchLibrary>();
        }

        /// <summary>
        /// Requires a durable <see cref="IJobDispatcher"/>: the host refuses to start when the dispatcher is the
        /// in-process adapter, which loses its queued jobs with its process. A deployment composes the outbox
        /// dispatcher or another durable adapter; a host for local development does not call this method.
        /// </summary>
        /// <returns>The same <see cref="IServiceCollection"/> so that calls can be chained.</returns>
        [PublicAPI]
        public IServiceCollection RequireDurableJobDispatcher()
        {
            ArgumentNullException.ThrowIfNull(serviceCollection);

            serviceCollection
                .AddOptions<DurableJobDispatcherRequirement>()
                .Validate<IJobDispatcher>(
                    (_, dispatcher) => dispatcher is not DefaultInProcessJobDispatcher,
                    DurableJobDispatcherRequirement.InProcessRefusedMessage
                )
                .ValidateOnStart();

            return serviceCollection;
        }
    }
}
