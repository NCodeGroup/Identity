// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NCode.Identity.Dispatch.InProcess;
using NCode.Identity.Dispatch.Options;
using NCode.Identity.Dispatch.Outbox;
using NCode.Identity.Json;
using NCode.Identity.Persistence;
using NCode.Registration;

namespace NCode.Identity.Dispatch;

/// <summary>
/// Provides opt-in extension methods for the <see cref="DispatchLibrary"/> builder, so a dispatcher registration cannot
/// be added without first calling <c>AddDispatchServices</c>. A package registers its jobs' kinds and handlers with
/// <c>AddDispatchJobHandler</c> on the service collection.
/// </summary>
[PublicAPI]
public static class DispatchLibraryRegistration
{
    /// <param name="builder">The dispatch-library builder returned by <c>AddDispatchServices</c>.</param>
    extension(IServiceBuilder<DispatchLibrary> builder)
    {
        /// <summary>
        /// Registers the built-in in-process, self-scheduling <see cref="IJobDispatcher"/> adapter: an in-memory queue
        /// drained by hosted workers that run up to <c>MaxConcurrentJobs</c> jobs at once and retry failed jobs with
        /// exponential back-off. The registration is a default (<c>TryAdd</c>), so a deployment that registered its own
        /// <see cref="IJobDispatcher"/> first keeps that adapter and only adds the hosted worker — omit this call
        /// entirely for a fully custom backend.
        /// </summary>
        /// <param name="configureOptions">
        /// An optional callback to configure the in-process queue's <see cref="InProcessJobDispatcherOptions"/>
        /// (capacity, full-queue behavior, and how many jobs run at once).
        /// </param>
        /// <returns>The same <see cref="IServiceBuilder{T}"/> so that calls can be chained.</returns>
        [PublicAPI]
        public IServiceBuilder<DispatchLibrary> AddInProcessJobDispatcher(
            Action<InProcessJobDispatcherOptions>? configureOptions = null
        )
        {
            var serviceCollection = builder.ServiceCollection;

            var optionsBuilder = serviceCollection
                .AddOptions<InProcessJobDispatcherOptions>()
                .ValidateOnStart();
            if (configureOptions is not null)
                optionsBuilder.Configure(configureOptions);

            serviceCollection.AddOptionsValidator<
                InProcessJobDispatcherOptions,
                InProcessJobDispatcherOptionsValidator
            >();

            serviceCollection.TryAddSingleton<InProcessJobQueue>();
            serviceCollection.TryAddSingleton<IJobDispatcher, DefaultInProcessJobDispatcher>();
            serviceCollection.AddHostedService<JobDispatchWorker>();

            return builder;
        }

        /// <summary>
        /// Registers the outbox <see cref="IJobDispatcher"/> adapter, which writes each job as a protected row in the
        /// unit of work of its change, and the hosted drainer that claims due rows, runs them with full-jitter back-off
        /// and parks a job after its last attempt. The registration is a default (<c>TryAdd</c>), so a deployment that
        /// registered its own <see cref="IJobDispatcher"/> first keeps that adapter. A host also registers the
        /// <see cref="IDispatchJobStore"/>, the <see cref="IDispatchPayloadProtector"/> and the
        /// <see cref="IDispatchJobOwnerContext"/> the outbox needs, and may register an
        /// <see cref="IDispatchCoordinator"/> that wakes the drainer, releases the claims of a departed node and bounds
        /// concurrent deliveries and gives the prune pass to one replica per interval; without one the drainer polls,
        /// claims expire on their own and every replica prunes. The drainer reports the outbox's backlog and attempts
        /// through the <see cref="DispatchMetrics.MeterName"/> meter, and a pass deletes delivered jobs older than
        /// <see cref="DispatchDrainOptions.DeliveredRetention"/>.
        /// </summary>
        /// <param name="configureOptions">
        /// An optional callback to configure the drain's <see cref="DispatchDrainOptions"/> (whether it runs, its poll
        /// interval, how long a claim lasts and how many jobs run at once).
        /// </param>
        /// <returns>The same <see cref="IServiceBuilder{T}"/> so that calls can be chained.</returns>
        [PublicAPI]
        public IServiceBuilder<DispatchLibrary> AddOutboxJobDispatcher(
            Action<DispatchDrainOptions>? configureOptions = null
        )
        {
            var serviceCollection = builder.ServiceCollection;

            var optionsBuilder = serviceCollection
                .AddOptions<DispatchDrainOptions>()
                .ValidateOnStart();
            if (configureOptions is not null)
                optionsBuilder.Configure(configureOptions);

            serviceCollection.AddOptionsValidator<
                DispatchDrainOptions,
                DispatchDrainOptionsValidator
            >();

            serviceCollection.TryAddSingleton(TimeProvider.System);
            serviceCollection.TryAddSingleton(Random.Shared);
            serviceCollection.AddSurrogateKeyGenerator();
            serviceCollection.AddPersistedPayloadSerializer();
            serviceCollection.TryAddSingleton<IJobDispatcher, OutboxJobDispatcher>();
            serviceCollection.TryAddSingleton<IDispatchJobRunner, DefaultDispatchJobRunner>();
            serviceCollection.TryAddSingleton<IDispatchCoordinator, NoDispatchCoordinator>();
            serviceCollection.AddHostedService<OutboxJobDrainer>();
            serviceCollection.AddHostedService<OutboxClaimReleaser>();
            // The outbox's instruments are created through the IMeterFactory (ADR-1197).
            serviceCollection.AddMetrics();
            serviceCollection.TryAddSingleton<OutboxMetrics>();
            serviceCollection.AddHostedService<OutboxBacklogReporter>();
            serviceCollection.AddHostedService<OutboxDeliveredPruneService>();

            return builder;
        }
    }
}
