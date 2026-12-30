// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NCode.Identity.Dispatch.Logging;
using NCode.Identity.Dispatch.Options;
using NCode.Identity.Json;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.Dispatch.Outbox;

/// <summary>
/// Drains the <see cref="IDispatchJobStore"/>: each pass claims the due jobs of the registered kinds under an expiring
/// claim, unprotects and runs them at once, then completes each job, retries it after a full-jitter back-off, or parks
/// it after its last attempt or when its payload cannot be read.
/// </summary>
// See ADR-1558.
internal sealed class OutboxJobDrainer(
    IStoreManagerFactory storeManagerFactory,
    IDispatchJobKindRegistry kindRegistry,
    IPersistedPayloadSerializer payloadSerializer,
    IDispatchPayloadProtector payloadProtector,
    IDispatchJobRunner jobRunner,
    IOptions<DispatchDrainOptions> optionsAccessor,
    TimeProvider timeProvider,
    ILogger<OutboxJobDrainer> logger
) : BackgroundService
{
    /// <summary>
    /// Gets the factory of the units of work that the drainer claims and records outcomes in.
    /// </summary>
    private IStoreManagerFactory StoreManagerFactory { get; } = storeManagerFactory;

    /// <summary>
    /// Gets the registry that finds the kind of each claimed job.
    /// </summary>
    private IDispatchJobKindRegistry KindRegistry { get; } = kindRegistry;

    /// <summary>
    /// Gets the serializer of stored payloads.
    /// </summary>
    private IPersistedPayloadSerializer PayloadSerializer { get; } = payloadSerializer;

    /// <summary>
    /// Gets the protector of stored payloads.
    /// </summary>
    private IDispatchPayloadProtector PayloadProtector { get; } = payloadProtector;

    /// <summary>
    /// Gets the runner of the handlers of a claimed job.
    /// </summary>
    private IDispatchJobRunner JobRunner { get; } = jobRunner;

    /// <summary>
    /// Gets the options of the drain.
    /// </summary>
    private DispatchDrainOptions Options { get; } = optionsAccessor.Value;

    /// <summary>
    /// Gets the clock that times the poll interval.
    /// </summary>
    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <summary>
    /// Gets the logger.
    /// </summary>
    private ILogger<OutboxJobDrainer> Logger { get; } = logger;

    /// <summary>
    /// Gets the owner that names this drainer in its claims.
    /// </summary>
    private string Owner { get; } = CreateOwner();

    private static string CreateOwner()
    {
        var owner = $"{Environment.MachineName}/{Guid.NewGuid():N}";
        return owner.Length <= DispatchJobClaim.MaxOwnerLength
            ? owner
            : owner[..DispatchJobClaim.MaxOwnerLength];
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Options.Enabled)
        {
            return;
        }

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var count = 0;
                try
                {
                    count = await DrainOnceAsync(stoppingToken);
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    Logger.OutboxDrainFailed(exception);
                }

                // A full pass is followed at once, as more jobs are likely due.
                if (count < Options.MaxConcurrentJobs)
                {
                    await Task.Delay(Options.PollInterval, TimeProvider, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The drain ends with the host; the claims of in-flight jobs expire.
        }
    }

    /// <summary>
    /// Claims the due jobs of the registered kinds, and runs them at once.
    /// </summary>
    /// <param name="stoppingToken">The token that signals the host is stopping.</param>
    /// <returns>The number of jobs that were claimed.</returns>
    internal async ValueTask<int> DrainOnceAsync(CancellationToken stoppingToken)
    {
        var kindNames = KindRegistry.Kinds.Select(kind => kind.Name).ToArray();
        if (kindNames.Length == 0)
        {
            return 0;
        }

        var claim = new DispatchJobClaim
        {
            Owner = Owner,
            Token = Guid.NewGuid(),
            Duration = Options.ClaimDuration,
            Kinds = kindNames,
            Limit = Options.MaxConcurrentJobs,
        };

        IReadOnlyList<ClaimedDispatchJob> claimed;
        await using (var unitOfWork = await StoreManagerFactory.CreateAsync(stoppingToken))
        {
            var store = unitOfWork.GetStore<IDispatchJobStore>();
            claimed = await store.ClaimAsync(claim, stoppingToken);
        }

        // The tasks are awaited together because the claimed jobs run at once.
        var tasks = claimed.Select(job => ProcessAsync(job, stoppingToken).AsTask()).ToArray();
        await Task.WhenAll(tasks);

        return claimed.Count;
    }

    private async ValueTask ProcessAsync(ClaimedDispatchJob claimed, CancellationToken stoppingToken)
    {
        var job = claimed.Job;
        var attempt = claimed.Attempt;
        var options = job.Options;

        if (attempt > options.MaxAttempts)
        {
            var kindName = job.Kind;
            var exhausted = new InvalidOperationException(
                "The job's attempts were exhausted before it ran."
            );
            Logger.OutboxJobParked(kindName, attempt, options.MaxAttempts, exhausted);
            await ParkAsync(claimed, exhausted, EventIds.OutboxJobParked, stoppingToken);
            return;
        }

        if (!KindRegistry.TryGetKind(job.Kind, out var kind))
        {
            var unknown = new InvalidOperationException(
                $"No dispatch job kind is registered under the name '{job.Kind}'."
            );
            Logger.OutboxJobPayloadUnreadable(job.Kind, unknown);
            await ParkAsync(claimed, unknown, EventIds.OutboxJobPayloadUnreadable, stoppingToken);
            return;
        }

        IDispatchJob dispatchJob;
        try
        {
            var payload = await PayloadProtector.UnprotectAsync(
                job.TenantId,
                job.Id,
                job.ProtectedPayload,
                stoppingToken
            );
            dispatchJob = kind.Deserialize(payload, PayloadSerializer);
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException)
        {
            Logger.OutboxJobPayloadUnreadable(kind.Name, exception);
            await ParkAsync(claimed, exception, EventIds.OutboxJobPayloadUnreadable, stoppingToken);
            return;
        }

        var context = new DispatchContext
        {
            DispatchId = job.Id,
            Attempt = attempt,
            MaxAttempts = options.MaxAttempts,
        };

        try
        {
            await JobRunner.RunAsync(kind, dispatchJob, context, job.TenantId, stoppingToken);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            if (attempt >= options.MaxAttempts)
            {
                Logger.OutboxJobParked(kind.Name, attempt, options.MaxAttempts, exception);
                await ParkAsync(claimed, exception, EventIds.OutboxJobParked, stoppingToken);
                return;
            }

            Logger.OutboxJobFailed(kind.Name, attempt, options.MaxAttempts, exception);
            var delay = DispatchBackoff.ComputeFullJitter(options, attempt, Random.Shared);
            await RetryAsync(claimed, delay, exception, stoppingToken);
            return;
        }

        await CompleteAsync(claimed, stoppingToken);
    }

    private async ValueTask CompleteAsync(ClaimedDispatchJob claimed, CancellationToken stoppingToken)
    {
        await using var unitOfWork = await StoreManagerFactory.CreateAsync(stoppingToken);
        var store = unitOfWork.GetStore<IDispatchJobStore>();
        var recorded = await store.CompleteAsync(
            claimed.Job.Id,
            claimed.ClaimToken,
            stoppingToken
        );
        LogClaimLost(recorded, claimed);
    }

    private async ValueTask RetryAsync(
        ClaimedDispatchJob claimed,
        TimeSpan delay,
        Exception exception,
        CancellationToken stoppingToken
    )
    {
        await using var unitOfWork = await StoreManagerFactory.CreateAsync(stoppingToken);
        var store = unitOfWork.GetStore<IDispatchJobStore>();
        var failure = CreateFailure(exception, EventIds.OutboxJobFailed);
        var recorded = await store.RetryAsync(
            claimed.Job.Id,
            claimed.ClaimToken,
            delay,
            failure,
            stoppingToken
        );
        LogClaimLost(recorded, claimed);
    }

    private async ValueTask ParkAsync(
        ClaimedDispatchJob claimed,
        Exception exception,
        int eventId,
        CancellationToken stoppingToken
    )
    {
        await using var unitOfWork = await StoreManagerFactory.CreateAsync(stoppingToken);
        var store = unitOfWork.GetStore<IDispatchJobStore>();
        var failure = CreateFailure(exception, eventId);
        var recorded = await store.ParkAsync(
            claimed.Job.Id,
            claimed.ClaimToken,
            failure,
            stoppingToken
        );
        LogClaimLost(recorded, claimed);
    }

    private static DispatchJobFailure CreateFailure(Exception exception, int eventId) =>
        new()
        {
            ExceptionType = exception.GetType().FullName ?? exception.GetType().Name,
            EventId = eventId,
        };

    private void LogClaimLost(bool recorded, ClaimedDispatchJob claimed)
    {
        if (!recorded)
        {
            Logger.OutboxJobClaimLost(claimed.Job.Kind);
        }
    }
}
