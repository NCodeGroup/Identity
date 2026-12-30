// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using NCode.Registration;

namespace NCode.Identity.Dispatch;

/// <summary>
/// Provides extension methods for <see cref="IServiceCollection"/> that register the kinds of dispatched jobs and their
/// handlers. A package that produces a job registers its kind itself, so the vocabulary of kinds is open and no
/// dispatcher names a kind.
/// </summary>
// See ADR-1558.
[PublicAPI]
public static class DispatchJobRegistration
{
    /// <param name="serviceCollection">The <see cref="IServiceCollection"/> to add services to.</param>
    extension(IServiceCollection serviceCollection)
    {
        /// <summary>
        /// Registers <typeparamref name="TJob"/> as the dispatch job kind named <paramref name="kind"/>, which the
        /// <see cref="IDispatchJobKindRegistry"/> that <c>AddDispatchServices</c> registers finds. A second call for
        /// the same name and job type applies its <paramref name="configureOptions"/> to the same kind.
        /// </summary>
        /// <param name="kind">The stable name of the kind, as <see cref="DispatchJobKind.IsValidName"/> checks
        /// it.</param>
        /// <param name="configureOptions">
        /// An optional callback to configure the kind's <see cref="DispatchJobKindOptions"/>: its timeout and its
        /// concurrency descriptor.
        /// </param>
        /// <typeparam name="TJob">The type of the jobs of the kind.</typeparam>
        /// <returns>The same <see cref="IServiceCollection"/> instance for method chaining.</returns>
        /// <exception cref="ArgumentException">Thrown when <paramref name="kind"/> is not a valid kind name, or when
        /// the configured options are not valid.</exception>
        /// <exception cref="InvalidOperationException">Thrown when another job type is registered under
        /// <paramref name="kind"/>, or <typeparamref name="TJob"/> is registered under another name.</exception>
        [PublicAPI]
        public IServiceCollection AddDispatchJobKind<TJob>(
            string kind,
            Action<DispatchJobKindOptions>? configureOptions = null
        )
            where TJob : class, IDispatchJob
        {
            ArgumentNullException.ThrowIfNull(serviceCollection);

            if (!DispatchJobKind.IsValidName(kind))
            {
                throw new ArgumentException(
                    $"The dispatch job kind name '{kind}' is not valid: it is 1 to {DispatchJobKind.MaxNameLength} lowercase ASCII letters and digits in words joined by '.' or '-', starting with a letter.",
                    nameof(kind)
                );
            }

            var registered = FindKind(serviceCollection, kind, typeof(TJob));
            var options = registered?.Options ?? new DispatchJobKindOptions();
            configureOptions?.Invoke(options);
            Validate(kind, options);

            if (registered is null)
            {
                var jobKind = new DispatchJobKind<TJob>(kind, options);
                serviceCollection.AddSingleton<DispatchJobKind>(jobKind);
            }

            return serviceCollection;
        }

        /// <summary>
        /// Registers <typeparamref name="TJob"/> as the dispatch job kind named <paramref name="kind"/>, as
        /// <c>AddDispatchJobKind</c> does, and <typeparamref name="THandler"/> as a scoped handler of its jobs. A job
        /// type may have several handlers, each registered by its own call.
        /// </summary>
        /// <param name="kind">The stable name of the kind, as <see cref="DispatchJobKind.IsValidName"/> checks
        /// it.</param>
        /// <param name="configureOptions">
        /// An optional callback to configure the kind's <see cref="DispatchJobKindOptions"/>: its timeout and its
        /// concurrency descriptor.
        /// </param>
        /// <typeparam name="TJob">The type of the jobs of the kind.</typeparam>
        /// <typeparam name="THandler">The handler of the jobs.</typeparam>
        /// <returns>The same <see cref="IServiceCollection"/> instance for method chaining.</returns>
        /// <exception cref="ArgumentException">Thrown when <paramref name="kind"/> is not a valid kind name, or when
        /// the configured options are not valid.</exception>
        /// <exception cref="InvalidOperationException">Thrown when another job type is registered under
        /// <paramref name="kind"/>, or <typeparamref name="TJob"/> is registered under another name.</exception>
        [PublicAPI]
        public IServiceCollection AddDispatchJobHandler<TJob, THandler>(
            string kind,
            Action<DispatchJobKindOptions>? configureOptions = null
        )
            where TJob : class, IDispatchJob
            where THandler : class, IDispatchJobHandler<TJob>
        {
            serviceCollection.AddDispatchJobKind<TJob>(kind, configureOptions);
            serviceCollection.TryAddEnumerableScoped<IDispatchJobHandler<TJob>, THandler>();

            return serviceCollection;
        }
    }

    /// <summary>
    /// Finds the kind registered under <paramref name="kind"/> for <paramref name="jobType"/>, and refuses a name or a
    /// job type that another registration holds.
    /// </summary>
    /// <param name="serviceCollection">The <see cref="IServiceCollection"/> that holds the registered kinds.</param>
    /// <param name="kind">The stable name of the kind.</param>
    /// <param name="jobType">The type of the jobs of the kind.</param>
    /// <returns>The registered kind, or <see langword="null"/> when neither the name nor the job type is
    /// registered.</returns>
    /// <exception cref="InvalidOperationException">Thrown when another job type is registered under
    /// <paramref name="kind"/>, or <paramref name="jobType"/> is registered under another name.</exception>
    private static DispatchJobKind? FindKind(
        IServiceCollection serviceCollection,
        string kind,
        Type jobType
    )
    {
        foreach (var descriptor in serviceCollection)
        {
            if (
                descriptor.ServiceType != typeof(DispatchJobKind)
                || descriptor.IsKeyedService
                || descriptor.ImplementationInstance is not DispatchJobKind registered
            )
            {
                continue;
            }

            var sameName = string.Equals(registered.Name, kind, StringComparison.Ordinal);
            var sameType = registered.JobType == jobType;
            if (sameName && sameType)
                return registered;

            if (sameName)
            {
                throw new InvalidOperationException(
                    $"The dispatch job kind '{kind}' is already registered for the job type '{registered.JobType}'."
                );
            }

            if (sameType)
            {
                throw new InvalidOperationException(
                    $"The job type '{jobType}' is already registered as the dispatch job kind '{registered.Name}'."
                );
            }
        }

        return null;
    }

    /// <summary>
    /// Checks the options of the kind named <paramref name="kind"/>.
    /// </summary>
    /// <param name="kind">The stable name of the kind.</param>
    /// <param name="options">The configured options of the kind.</param>
    /// <exception cref="ArgumentException">Thrown when the timeout is not greater than zero or is longer than
    /// <see cref="DispatchJobKindOptions.MaxTimeout"/>, when the concurrency limit is negative, or when the limit and
    /// the concurrency key are not set together.</exception>
    private static void Validate(string kind, DispatchJobKindOptions options)
    {
        if (options.Timeout <= TimeSpan.Zero || options.Timeout > DispatchJobKindOptions.MaxTimeout)
        {
            throw new ArgumentException(
                $"The dispatch job kind '{kind}' has a Timeout of {options.Timeout}; it must be greater than zero and at most {DispatchJobKindOptions.MaxTimeout}."
            );
        }

        if (options.MaxConcurrency < 0)
        {
            throw new ArgumentException(
                $"The dispatch job kind '{kind}' has a MaxConcurrency of {options.MaxConcurrency}; it must be at least 0."
            );
        }

        if ((options.MaxConcurrency > 0) != (options.ConcurrencyKey is not null))
        {
            throw new ArgumentException(
                $"The dispatch job kind '{kind}' sets a MaxConcurrency of {options.MaxConcurrency} with{(options.ConcurrencyKey is null ? "out" : "")} a ConcurrencyKey; a MaxConcurrency of 1 or more needs a ConcurrencyKey, and a ConcurrencyKey needs it."
            );
        }
    }
}
