// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NCode.Identity.Dispatch.Logging;
using NCode.Identity.Dispatch.Options;
using NCode.Identity.Json;
using NCode.Identity.Persistence;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.Dispatch.Outbox;

/// <summary>
/// Drains the <see cref="IDispatchJobStore"/>: each pass claims the due jobs of the kinds its runner runs under an
/// expiring claim, unprotects and runs them at once, then completes each job, retries it after a full-jitter back-off,
/// or parks it after its last attempt or when its payload cannot be read. A wake from the coordinator ends the wait for
/// the next pass early, and a job whose concurrency bound is full is deferred without spending an attempt.
/// </summary>
/// <remarks>
/// One job's failure never fails the pass: a failure to read its payload that may pass and a handler's failure each
/// fail the attempt, and an outcome that cannot be recorded is logged and the job's claim expires. Each outcome is
/// recorded on its own bounded token, so a host that stops as a job ends still records it.
/// </remarks>
// See ADR-1558.
[SuppressMessage(
    "Design",
    "NCID0003",
    Justification = "Each outcome follows the job's effect and is recorded on its own bounded token, so the methods that record one take no token (ADR-1351)."
)]
internal sealed class OutboxJobDrainer(
    IStoreManagerFactory storeManagerFactory,
    IDispatchJobKindRegistry kindRegistry,
    IPersistedPayloadSerializer payloadSerializer,
    IDispatchPayloadProtector payloadProtector,
    IDispatchJobRunner jobRunner,
    IDispatchCoordinator coordinator,
    OutboxMetrics metrics,
    IOptions<DispatchDrainOptions> optionsAccessor,
    TimeProvider timeProvider,
    Random random,
    ILogger<OutboxJobDrainer> logger
) : BackgroundService
{
    /// <summary>
    /// Creates the failure a retry or a park records: the exception's type and the event it was logged under, never its
    /// message.
    /// </summary>
    /// <param name="exception">The exception that failed the attempt.</param>
    /// <param name="eventId">The identifier of the event the failure was logged under.</param>
    /// <returns>The failure to record.</returns>
    private static DispatchJobFailure CreateFailure(Exception exception, int eventId) =>
        new()
        {
            ExceptionType = exception.GetType().FullName ?? exception.GetType().Name,
            EventId = eventId,
        };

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
    /// Gets the coordinator that wakes the drainer, names its claims' owner and grants permits.
    /// </summary>
    private IDispatchCoordinator Coordinator { get; } = coordinator;

    /// <summary>
    /// Gets the instruments that count each attempt.
    /// </summary>
    private OutboxMetrics Metrics { get; } = metrics;

    /// <summary>
    /// Gets the options of the drain.
    /// </summary>
    private DispatchDrainOptions Options { get; } = optionsAccessor.Value;

    /// <summary>
    /// Gets the clock that times the poll interval and bounds the recording of each outcome.
    /// </summary>
    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <summary>
    /// Gets the source of the jitter that randomizes each delay.
    /// </summary>
    private Random Random { get; } = random;

    /// <summary>
    /// Gets the logger.
    /// </summary>
    private ILogger<OutboxJobDrainer> Logger { get; } = logger;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Options.Enabled)
        {
            return;
        }

        var channelOptions = new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropWrite,
            SingleReader = true,
        };
        var wakes = Channel.CreateBounded<DispatchWake>(channelOptions);
        var pump = PumpWakesAsync(wakes.Writer, stoppingToken).AsTask();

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

                // A full pass is followed at once, as more jobs are likely due, so the drainer waits only after a pass
                // with room left, on a delay rather than a periodic timer's fixed cadence, and a wake ends the wait.
                if (count < Options.MaxConcurrentJobs)
                {
                    await WaitForWakeAsync(wakes.Reader, stoppingToken);
                }
            }
        }
        catch (Exception) when (stoppingToken.IsCancellationRequested)
        {
            // The drain ends with the host; the claims of in-flight jobs expire.
        }

        await pump;
    }

    /// <summary>
    /// Waits until the poll interval passes or a wake arrives, whichever is first.
    /// </summary>
    /// <param name="reader">The reader of the wakes the pump collects.</param>
    /// <param name="stoppingToken">The token that signals the host is stopping.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    private async ValueTask WaitForWakeAsync(
        ChannelReader<DispatchWake> reader,
        CancellationToken stoppingToken
    )
    {
        using var interval = new CancellationTokenSource(Options.PollInterval, TimeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            stoppingToken,
            interval.Token
        );
        try
        {
            await reader.WaitToReadAsync(linked.Token);
            reader.TryRead(out _);
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            // The poll interval passed without a wake.
        }
    }

    /// <summary>
    /// Collects the coordinator's wakes until the host stops. A watch that fails is logged and opened again after the
    /// poll interval, and the drainer polls meanwhile.
    /// </summary>
    /// <param name="writer">The writer that keeps at most one wake for the drainer to take.</param>
    /// <param name="stoppingToken">The token that signals the host is stopping.</param>
    /// <returns>The <see cref="ValueTask"/> that ends when the host stops.</returns>
    private async ValueTask PumpWakesAsync(
        ChannelWriter<DispatchWake> writer,
        CancellationToken stoppingToken
    )
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var wakes = Coordinator.WatchWakesAsync(stoppingToken);
                    await foreach (var wake in wakes.WithCancellation(stoppingToken))
                    {
                        writer.TryWrite(wake);
                    }
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    Logger.OutboxWakeWatchFailed(exception);
                }

                // The watch is opened again after a back-off of one poll interval, so a failing provider is not retried
                // in a tight loop; it is no periodic work.
                await Task.Delay(Options.PollInterval, TimeProvider, stoppingToken);
            }
        }
        catch (Exception) when (stoppingToken.IsCancellationRequested)
        {
            // The pump ends with the host.
        }
    }

    /// <summary>
    /// Claims the due jobs of the kinds the runner runs, and runs them at once. A kind the runner doesn't run stays for
    /// a node that runs it.
    /// </summary>
    /// <param name="stoppingToken">The token that signals the host is stopping.</param>
    /// <returns>The number of jobs that were claimed.</returns>
    internal async ValueTask<int> DrainOnceAsync(CancellationToken stoppingToken)
    {
        stoppingToken.ThrowIfCancellationRequested();

        var kindNames = KindRegistry
            .Kinds.Where(JobRunner.CanRun)
            .Select(kind => kind.Name)
            .ToArray();
        if (kindNames.Length == 0)
        {
            return 0;
        }

        var owner = await Coordinator.GetClaimOwnerAsync(stoppingToken);
        var claim = new DispatchJobClaim
        {
            Owner = owner,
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

    /// <summary>
    /// Runs one claimed job and records its outcome: it completes the job, retries it after a back-off, or parks it.
    /// Only the host stopping ends it without an outcome.
    /// </summary>
    /// <param name="claimed">The claimed job.</param>
    /// <param name="stoppingToken">The token that signals the host is stopping.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    private async ValueTask ProcessAsync(
        ClaimedDispatchJob claimed,
        CancellationToken stoppingToken
    )
    {
        var job = claimed.Job;
        var attempt = claimed.Attempt;
        var options = job.Options;

        if (attempt > options.MaxAttempts)
        {
            var exhausted = new InvalidOperationException(
                "The job's attempts were exhausted before it ran."
            );
            Logger.OutboxJobParked(job.Kind, attempt, options.MaxAttempts, exhausted);
            await ParkAsync(claimed, exhausted, EventIds.OutboxJobParked);
            return;
        }

        if (!KindRegistry.TryGetKind(job.Kind, out var kind))
        {
            var unknown = new InvalidOperationException(
                $"No dispatch job kind is registered under the name '{job.Kind}'."
            );
            Logger.OutboxJobPayloadUnreadable(job.Kind, unknown);
            await ParkAsync(claimed, unknown, EventIds.OutboxJobPayloadUnreadable);
            return;
        }

        IDispatchJob dispatchJob;
        try
        {
            dispatchJob = await ReadAsync(job, kind, stoppingToken);
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException)
        {
            Logger.OutboxJobPayloadUnreadable(kind.Name, exception);
            await ParkAsync(claimed, exception, EventIds.OutboxJobPayloadUnreadable);
            return;
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            // Any other failure to read the payload, such as a key management service that can't be reached, may pass,
            // so it fails the attempt as a handler's failure does.
            await FailAsync(claimed, kind, exception);
            return;
        }

        DispatchPermits? permits;
        try
        {
            permits = await TryAcquirePermitsAsync(kind, dispatchJob, job.TenantId, stoppingToken);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            // A concurrency key that cannot be computed fails the attempt as a handler's failure does.
            await FailAsync(claimed, kind, exception);
            return;
        }

        if (permits is null)
        {
            await DeferAsync(claimed, kind);
            return;
        }

        var context = new DispatchContext
        {
            DispatchId = job.Id,
            Attempt = attempt,
            MaxAttempts = options.MaxAttempts,
        };

        // The permits are released however the run ends, a host that stops included.
        await using (permits)
        {
            try
            {
                await JobRunner.RunAsync(kind, dispatchJob, context, job.TenantId, stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                await FailAsync(claimed, kind, exception);
                return;
            }

            await CompleteAsync(claimed);
        }
    }

    /// <summary>
    /// Takes the permits that bound a job's delivery: one for its kind's concurrency key at the limit the kind
    /// declares, and one for its tenant. A bound that cannot be decided because the coordinator fails defers a job of a
    /// kind that declares a limit, which waits for a permit, and lets a job of a tenant run, because the tenant bound
    /// protects only fairness.
    /// </summary>
    /// <param name="kind">The job's kind.</param>
    /// <param name="dispatchJob">The job to deliver.</param>
    /// <param name="tenantId">The identifier of the tenant that owns the job, or <see langword="null"/> for the
    /// platform.</param>
    /// <param name="stoppingToken">The token that signals the host is stopping.</param>
    /// <returns>The permits to release once the job ends, or <see langword="null"/> when a bound is full.</returns>
    private async ValueTask<DispatchPermits?> TryAcquirePermitsAsync(
        DispatchJobKind kind,
        IDispatchJob dispatchJob,
        string? tenantId,
        CancellationToken stoppingToken
    )
    {
        var permits = new DispatchPermits(Logger);

        var kindOptions = kind.Options;
        var concurrencyKey = kindOptions.ConcurrencyKey;
        if (kindOptions.MaxConcurrency >= 1 && concurrencyKey is not null)
        {
            var request = new DispatchPermitRequest
            {
                Scope = DispatchPermitScopes.ConcurrencyKey,
                Kind = kind.Name,
                Key = concurrencyKey(dispatchJob),
                Limit = kindOptions.MaxConcurrency,
            };

            // A job of a kind that declares a limit waits for a permit it cannot get.
            if (!await TryTakePermitAsync(permits, kind, request, false, stoppingToken))
            {
                await permits.DisposeAsync();
                return null;
            }
        }

        if (tenantId is not null && Options.MaxInFlightPerTenant >= 1)
        {
            var request = new DispatchPermitRequest
            {
                Scope = DispatchPermitScopes.Tenant,
                Key = tenantId,
                Limit = Options.MaxInFlightPerTenant,
            };

            // The tenant bound protects only fairness, so a coordinator that fails costs only that.
            if (!await TryTakePermitAsync(permits, kind, request, true, stoppingToken))
            {
                await permits.DisposeAsync();
                return null;
            }
        }

        return permits;
    }

    /// <summary>
    /// Asks the coordinator for one permit and adds it to the job's permits. A coordinator that fails is logged, and
    /// the job goes on only when the bound is one that <paramref name="failOpen"/> lets it run without.
    /// </summary>
    /// <param name="permits">The permits the job holds so far.</param>
    /// <param name="kind">The job's kind.</param>
    /// <param name="request">The permit to ask for.</param>
    /// <param name="failOpen"><see langword="true"/> when the job runs without the permit if the bound cannot be
    /// decided.</param>
    /// <param name="stoppingToken">The token that signals the host is stopping.</param>
    /// <returns><see langword="true"/> when the job may go on; <see langword="false"/> when the bound is full or cannot
    /// be decided and the job waits for it.</returns>
    private async ValueTask<bool> TryTakePermitAsync(
        DispatchPermits permits,
        DispatchJobKind kind,
        DispatchPermitRequest request,
        bool failOpen,
        CancellationToken stoppingToken
    )
    {
        IAsyncDisposable? permit;
        try
        {
            permit = await Coordinator.TryAcquirePermitAsync(request, stoppingToken);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            Logger.OutboxPermitUnavailable(kind.Name, request.Scope, exception);
            return failOpen;
        }

        if (permit is null)
        {
            return false;
        }

        permits.Add(permit);
        return true;
    }

    /// <summary>
    /// Defers a claimed job that found no permit: it is due again after a delay that is randomized between half of
    /// <see cref="DispatchDrainOptions.PermitDeferral"/> and all of it, and spends no attempt.
    /// </summary>
    /// <param name="claimed">The claimed job.</param>
    /// <param name="kind">The job's kind.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    private ValueTask DeferAsync(ClaimedDispatchJob claimed, DispatchJobKind kind)
    {
        var fraction = 0.5 + (Random.NextDouble() / 2);
        var delay = Options.PermitDeferral * fraction;
        Logger.OutboxJobDeferred(kind.Name, delay);
        return RecordAsync(
            claimed,
            (store, cancellationToken) =>
                store.DeferAsync(claimed.Job.Id, claimed.ClaimToken, delay, cancellationToken)
        );
    }

    /// <summary>
    /// Unprotects and deserializes the payload of a claimed job.
    /// </summary>
    /// <param name="job">The claimed job's record.</param>
    /// <param name="kind">The job's kind.</param>
    /// <param name="stoppingToken">The token that signals the host is stopping.</param>
    /// <returns>The job to run.</returns>
    /// <exception cref="CryptographicException">Thrown when the payload does not decrypt.</exception>
    /// <exception cref="JsonException">Thrown when the payload is not a job of the kind.</exception>
    private async ValueTask<IDispatchJob> ReadAsync(
        DispatchJobRecord job,
        DispatchJobKind kind,
        CancellationToken stoppingToken
    )
    {
        var payload = await PayloadProtector.UnprotectAsync(
            job.TenantId,
            job.Id,
            job.ProtectedPayload,
            stoppingToken
        );
        return kind.Deserialize(payload, PayloadSerializer);
    }

    /// <summary>
    /// Fails the attempt of a claimed job: it retries the job after a full-jitter back-off, or parks it after its last
    /// attempt.
    /// </summary>
    /// <param name="claimed">The claimed job.</param>
    /// <param name="kind">The job's kind.</param>
    /// <param name="exception">The exception that failed the attempt.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    private async ValueTask FailAsync(
        ClaimedDispatchJob claimed,
        DispatchJobKind kind,
        Exception exception
    )
    {
        var attempt = claimed.Attempt;
        var options = claimed.Job.Options;

        if (attempt >= options.MaxAttempts)
        {
            Logger.OutboxJobParked(kind.Name, attempt, options.MaxAttempts, exception);
            await ParkAsync(claimed, exception, EventIds.OutboxJobParked);
            return;
        }

        Logger.OutboxJobFailed(kind.Name, attempt, options.MaxAttempts, exception);
        var delay = DispatchBackoff.ComputeFullJitter(options, attempt, Random);
        await RetryAsync(claimed, delay, exception);
    }

    /// <summary>
    /// Records that a claimed job was delivered.
    /// </summary>
    /// <param name="claimed">The claimed job.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    private ValueTask CompleteAsync(ClaimedDispatchJob claimed)
    {
        var metricKind = GetMetricKind(claimed);
        Metrics.Delivered(metricKind);
        return RecordAsync(
            claimed,
            (store, cancellationToken) =>
                store.CompleteAsync(claimed.Job.Id, claimed.ClaimToken, cancellationToken)
        );
    }

    /// <summary>
    /// Records that a claimed job is due again after a delay.
    /// </summary>
    /// <param name="claimed">The claimed job.</param>
    /// <param name="delay">The delay after which the job is due again.</param>
    /// <param name="exception">The exception that failed the attempt.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    private ValueTask RetryAsync(ClaimedDispatchJob claimed, TimeSpan delay, Exception exception)
    {
        var metricKind = GetMetricKind(claimed);
        Metrics.Failed(metricKind);
        var failure = CreateFailure(exception, EventIds.OutboxJobFailed);
        return RecordAsync(
            claimed,
            (store, cancellationToken) =>
                store.RetryAsync(
                    claimed.Job.Id,
                    claimed.ClaimToken,
                    delay,
                    failure,
                    cancellationToken
                )
        );
    }

    /// <summary>
    /// Records that a claimed job is parked, so no drainer claims it again.
    /// </summary>
    /// <param name="claimed">The claimed job.</param>
    /// <param name="exception">The exception that parks the job.</param>
    /// <param name="eventId">The identifier of the event the failure was logged under.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    private ValueTask ParkAsync(ClaimedDispatchJob claimed, Exception exception, int eventId)
    {
        var metricKind = GetMetricKind(claimed);
        Metrics.Failed(metricKind);
        var failure = CreateFailure(exception, eventId);
        return RecordAsync(
            claimed,
            (store, cancellationToken) =>
                store.ParkAsync(claimed.Job.Id, claimed.ClaimToken, failure, cancellationToken)
        );
    }

    /// <summary>
    /// Gets the name that a claimed job's kind records under in metrics: the kind's name when this node registers it,
    /// otherwise <see langword="null"/>, so a row never creates a series with a value it chose.
    /// </summary>
    /// <param name="claimed">The claimed job.</param>
    /// <returns>The name of the registered kind, or <see langword="null"/>.</returns>
    private string? GetMetricKind(ClaimedDispatchJob claimed) =>
        KindRegistry.TryGetKind(claimed.Job.Kind, out var kind) ? kind.Name : null;

    /// <summary>
    /// Records the outcome of a claimed job in a unit of work of its own, on a token that only
    /// <see cref="PostCommitWork.Timeout"/> cancels, and logs a failure instead of throwing it, so the job's claim
    /// expires and another pass claims it again.
    /// </summary>
    /// <param name="claimed">The claimed job.</param>
    /// <param name="write">The write that records the outcome and returns whether the job still held its claim.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    private async ValueTask RecordAsync(
        ClaimedDispatchJob claimed,
        Func<IDispatchJobStore, CancellationToken, ValueTask<bool>> write
    )
    {
        try
        {
            await PostCommitWork.RunAsync(TimeProvider, WriteAsync, (claimed, write));
        }
        catch (Exception exception)
        {
            Logger.OutboxJobOutcomeNotRecorded(claimed.Job.Kind, exception);
        }
    }

    /// <summary>
    /// Runs the write that records the outcome of a claimed job in a unit of work of its own, and logs a claim that
    /// another drainer took first.
    /// </summary>
    /// <param name="state">The claimed job and the write that records its outcome.</param>
    /// <param name="cancellationToken">The token that bounds the write.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    private async ValueTask WriteAsync(
        (
            ClaimedDispatchJob Claimed,
            Func<IDispatchJobStore, CancellationToken, ValueTask<bool>> Write
        ) state,
        CancellationToken cancellationToken
    )
    {
        await using var unitOfWork = await StoreManagerFactory.CreateAsync(cancellationToken);
        var store = unitOfWork.GetStore<IDispatchJobStore>();
        var recorded = await state.Write(store, cancellationToken);
        if (!recorded)
        {
            Logger.OutboxJobClaimLost(state.Claimed.Job.Kind);
        }
    }
}
