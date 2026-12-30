// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NCode.Identity.Dispatch.InProcess;
using NCode.Identity.Dispatch.Logging;

namespace NCode.Identity.Dispatch;

/// <summary>
/// Runs the <see cref="IDispatchJobHandler{TJob}"/>s of a job's kind, shared by the in-process worker and the outbox.
/// </summary>
// See ADR-1558.
internal static class DispatchJobHandlers
{
    /// <summary>
    /// Gets the binding of each kind's job type: the closed <see cref="IDispatchJobHandler{TJob}"/> service type to
    /// resolve and the delegate that invokes it.
    /// </summary>
    // Handler instances are resolved per attempt from a fresh scope so scoped dependencies bind correctly.
    private static ConcurrentDictionary<Type, DispatchJobHandlerBinding> BindingCache { get; } =
        new();

    /// <summary>
    /// Gets the closed <see cref="IDispatchJobHandler{TJob}"/> service type that runs the jobs of a kind.
    /// </summary>
    /// <param name="kind">The job's kind.</param>
    /// <returns>The service type of the kind's handlers.</returns>
    public static Type GetHandlerType(DispatchJobKind kind) => GetBinding(kind.JobType).ServiceType;

    /// <summary>
    /// Runs every registered handler of the job, on a token its kind's timeout cancels, and returns the first failure,
    /// or <see langword="null"/> when none failed.
    /// </summary>
    /// <param name="services">The service provider of the attempt's scope, which resolves the handlers.</param>
    /// <param name="kind">The job's kind.</param>
    /// <param name="job">The job to execute.</param>
    /// <param name="context">The <see cref="DispatchContext"/> describing the current attempt.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="stoppingToken">The token that ends the host.</param>
    /// <returns>The first failure, or <see langword="null"/> when none failed.</returns>
    public static async ValueTask<Exception?> RunAsync(
        IServiceProvider services,
        DispatchJobKind kind,
        IDispatchJob job,
        DispatchContext context,
        ILogger logger,
        CancellationToken stoppingToken
    )
    {
        var binding = GetBinding(kind.JobType);

        var handlers = services.GetServices(binding.ServiceType).OfType<object>().ToList();

        if (handlers.Count == 0)
        {
            logger.NoJobHandlerRegistered(binding.ServiceType.Name, kind.Name);
            return null;
        }

        using var attemptSource = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        attemptSource.CancelAfter(kind.Options.Timeout);
        var attemptToken = attemptSource.Token;

        Exception? failure = null;
        foreach (var handler in handlers)
        {
            try
            {
                await binding.Invoker(handler, job, context, attemptToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                // A handler's own timeout fails the attempt like any other failure; only the host stopping ends the
                // job.
                failure ??= exception;
            }
        }

        return failure;
    }

    /// <summary>
    /// Gets the cached binding of a job type, and creates it on first use.
    /// </summary>
    /// <param name="jobType">The job type of a kind.</param>
    /// <returns>The binding of <paramref name="jobType"/>.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the handler type declares no <c>HandleAsync</c>
    /// method.</exception>
    private static DispatchJobHandlerBinding GetBinding(Type jobType) =>
        BindingCache.GetOrAdd(
            jobType,
            static type =>
            {
                var serviceType = typeof(IDispatchJobHandler<>).MakeGenericType(type);
                var method =
                    serviceType.GetMethod(nameof(IDispatchJobHandler<IDispatchJob>.HandleAsync))
                    ?? throw new InvalidOperationException(
                        $"The handler type '{serviceType}' does not declare a HandleAsync method."
                    );

                JobHandlerInvoker invoker = (handler, job, context, cancellationToken) =>
                    (ValueTask)(
                        method.Invoke(
                            handler,
                            BindingFlags.DoNotWrapExceptions,
                            null,
                            [job, context, cancellationToken],
                            null
                        )
                        ?? throw new InvalidOperationException(
                            "The dispatch handler returned a null result."
                        )
                    );

                return new DispatchJobHandlerBinding(serviceType, invoker);
            }
        );
}
