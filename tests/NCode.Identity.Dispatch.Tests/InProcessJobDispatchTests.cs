// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NCode.Identity.Dispatch.InProcess;
using NCode.Identity.Dispatch.Options;
using NCode.Identity.Persistence.Stores;
using Xunit;

namespace NCode.Identity.Dispatch;

public class InProcessJobDispatchTests
{
    private static DispatchOptions FastOptions { get; } =
        new()
        {
            MaxAttempts = 3,
            InitialBackoff = TimeSpan.FromMilliseconds(1),
            BackoffFactor = 1.0,
            MaxBackoff = TimeSpan.FromMilliseconds(5),
        };

    private sealed record RecordingJob : IDispatchJob
    {
        public required string Name { get; init; }
    }

    private sealed class RecordingHandler(int throwTimes) : IDispatchJobHandler<RecordingJob>
    {
        private TaskCompletionSource SucceededSource { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource FinalAttempt { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<DispatchContext> Attempts { get; } = [];
        public Task Succeeded => SucceededSource.Task;
        public Task FinalAttemptStarted => FinalAttempt.Task;

        public ValueTask HandleAsync(
            RecordingJob job,
            DispatchContext context,
            CancellationToken cancellationToken
        )
        {
            Attempts.Add(context);

            if (context.Attempt == context.MaxAttempts)
                FinalAttempt.TrySetResult();

            if (context.Attempt <= throwTimes)
                throw new InvalidOperationException("boom");

            SucceededSource.TrySetResult();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FailsFirstAttemptHandler(Exception failure)
        : IDispatchJobHandler<RecordingJob>
    {
        public ConcurrentQueue<int> Attempts { get; } = [];
        public TaskCompletionSource Retried { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask HandleAsync(
            RecordingJob job,
            DispatchContext context,
            CancellationToken cancellationToken
        )
        {
            Attempts.Enqueue(context.Attempt);

            if (context.Attempt == 1)
                return ValueTask.FromException(failure);

            Retried.TrySetResult();
            return ValueTask.CompletedTask;
        }
    }

    private sealed record GatedJob : IDispatchJob
    {
        public required bool WaitsForRelease { get; init; }
    }

    private sealed class GatedHandler : IDispatchJobHandler<GatedJob>
    {
        public TaskCompletionSource GatedStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource UngatedCompleted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask HandleAsync(
            GatedJob job,
            DispatchContext context,
            CancellationToken cancellationToken
        )
        {
            if (!job.WaitsForRelease)
            {
                UngatedCompleted.TrySetResult();
                return;
            }

            GatedStarted.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
        }
    }

    private sealed record SlowJob : IDispatchJob;

    private sealed record UnregisteredJob : IDispatchJob;

    private sealed class SlowFirstAttemptHandler : IDispatchJobHandler<SlowJob>
    {
        public ConcurrentQueue<int> Attempts { get; } = [];
        public TaskCompletionSource Retried { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask HandleAsync(
            SlowJob job,
            DispatchContext context,
            CancellationToken cancellationToken
        )
        {
            Attempts.Enqueue(context.Attempt);

            if (context.Attempt == 1)
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);

            Retried.TrySetResult();
        }
    }

    private sealed class FakeUnitOfWork : IStoreManager
    {
        private List<Action> Callbacks { get; } = [];

        public void OnSaved(Action callback) => Callbacks.Add(callback);

        public ValueTask SaveChangesAsync(CancellationToken cancellationToken)
        {
            var callbacks = Callbacks.ToArray();
            Callbacks.Clear();
            foreach (var callback in callbacks)
            {
                callback();
            }

            return ValueTask.CompletedTask;
        }

        public TStore GetStore<TStore>()
            where TStore : IStore => throw new NotSupportedException();

        public object? GetService(Type serviceType) => throw new NotSupportedException();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class TestHostApplicationLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() { }
    }

    private static async ValueTask<(
        ServiceProvider Provider,
        JobDispatchWorker Worker,
        IJobDispatcher Dispatcher
    )> StartAsync(
        Action<IServiceCollection> registerHandlers,
        int? maxConcurrentJobs,
        CancellationToken cancellationToken
    )
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLogging();
        serviceCollection.AddOptions();
        serviceCollection.AddSingleton<IHostApplicationLifetime, TestHostApplicationLifetime>();
        serviceCollection.AddSingleton<InProcessJobQueue>();
        serviceCollection.AddSingleton<IJobDispatcher, DefaultInProcessJobDispatcher>();
        serviceCollection.AddDispatchServices();
        serviceCollection.AddDispatchJobKind<RecordingJob>("test-recording");
        serviceCollection.AddDispatchJobKind<GatedJob>("test-gated");
        serviceCollection.AddDispatchJobKind<SlowJob>(
            "test-slow",
            options => options.Timeout = TimeSpan.FromMilliseconds(100)
        );

        registerHandlers(serviceCollection);

        if (maxConcurrentJobs is { } value)
        {
            serviceCollection.Configure<InProcessJobDispatcherOptions>(options =>
                options.MaxConcurrentJobs = value
            );
        }

        var provider = serviceCollection.BuildServiceProvider();

        var worker = new JobDispatchWorker(
            provider.GetRequiredService<InProcessJobQueue>(),
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<IOptions<InProcessJobDispatcherOptions>>(),
            provider.GetRequiredService<ILogger<JobDispatchWorker>>()
        );
        await worker.StartAsync(cancellationToken);

        return (provider, worker, provider.GetRequiredService<IJobDispatcher>());
    }

    private static ValueTask<(
        ServiceProvider Provider,
        JobDispatchWorker Worker,
        IJobDispatcher Dispatcher
    )> StartAsync<TJob>(
        IReadOnlyList<IDispatchJobHandler<TJob>> handlers,
        int? maxConcurrentJobs,
        CancellationToken cancellationToken
    )
        where TJob : class, IDispatchJob =>
        StartAsync(
            serviceCollection =>
            {
                foreach (var handler in handlers)
                {
                    serviceCollection.AddSingleton<IDispatchJobHandler<TJob>>(handler);
                }
            },
            maxConcurrentJobs,
            cancellationToken
        );

    private static ValueTask<(
        ServiceProvider Provider,
        JobDispatchWorker Worker,
        IJobDispatcher Dispatcher
    )> StartAsync<TJob>(
        IDispatchJobHandler<TJob> handler,
        int? maxConcurrentJobs,
        CancellationToken cancellationToken
    )
        where TJob : class, IDispatchJob =>
        StartAsync<TJob>([handler], maxConcurrentJobs, cancellationToken);

    #region DispatchAsync Tests

    [Fact]
    public async Task DispatchAsync_WhenHandlerSucceeds_InvokesHandlerOnce()
    {
        var handler = new RecordingHandler(throwTimes: 0);
        var (provider, worker, dispatcher) = await StartAsync(
            handler,
            maxConcurrentJobs: null,
            CancellationToken.None
        );

        await dispatcher.DispatchAsync(new RecordingJob { Name = "value" }, FastOptions);
        await handler.Succeeded.WaitAsync(TimeSpan.FromSeconds(5));

        await worker.StopAsync(CancellationToken.None);
        await provider.DisposeAsync();

        Assert.Single(handler.Attempts);
        Assert.Equal(1, handler.Attempts[0].Attempt);
    }

    [Fact]
    public async Task DispatchAsync_WhenHandlerThrowsThenSucceeds_RetriesUntilSuccess()
    {
        var handler = new RecordingHandler(throwTimes: 1);
        var (provider, worker, dispatcher) = await StartAsync(
            handler,
            maxConcurrentJobs: null,
            CancellationToken.None
        );

        await dispatcher.DispatchAsync(new RecordingJob { Name = "value" }, FastOptions);
        await handler.Succeeded.WaitAsync(TimeSpan.FromSeconds(5));

        await worker.StopAsync(CancellationToken.None);
        await provider.DisposeAsync();

        Assert.Equal(2, handler.Attempts.Count);
        Assert.Equal([1, 2], handler.Attempts.Select(x => x.Attempt));
    }

    [Fact]
    public async Task DispatchAsync_WhenHandlerAlwaysThrows_StopsAfterMaxAttempts()
    {
        var handler = new RecordingHandler(throwTimes: int.MaxValue);
        var (provider, worker, dispatcher) = await StartAsync(
            handler,
            maxConcurrentJobs: null,
            CancellationToken.None
        );

        await dispatcher.DispatchAsync(new RecordingJob { Name = "value" }, FastOptions);
        await handler.FinalAttemptStarted.WaitAsync(TimeSpan.FromSeconds(5));

        await worker.StopAsync(CancellationToken.None);
        await provider.DisposeAsync();

        Assert.Equal(FastOptions.MaxAttempts, handler.Attempts.Count);
    }

    [Fact]
    public async Task DispatchAsync_AcrossRetries_KeepsSameDispatchId()
    {
        var handler = new RecordingHandler(throwTimes: 2);
        var (provider, worker, dispatcher) = await StartAsync(
            handler,
            maxConcurrentJobs: null,
            CancellationToken.None
        );

        await dispatcher.DispatchAsync(new RecordingJob { Name = "value" }, FastOptions);
        await handler.Succeeded.WaitAsync(TimeSpan.FromSeconds(5));

        await worker.StopAsync(CancellationToken.None);
        await provider.DisposeAsync();

        Assert.Equal(3, handler.Attempts.Count);
        var dispatchId = handler.Attempts[0].DispatchId;
        Assert.NotEqual(Guid.Empty, dispatchId);
        Assert.All(handler.Attempts, context => Assert.Equal(dispatchId, context.DispatchId));
    }

    [Fact]
    public async Task DispatchAsync_WhenAJobWaits_RunsTheNextJobAlongsideIt()
    {
        var handler = new GatedHandler();
        var (provider, worker, dispatcher) = await StartAsync(
            handler,
            maxConcurrentJobs: 2,
            CancellationToken.None
        );

        await dispatcher.DispatchAsync(new GatedJob { WaitsForRelease = true }, FastOptions);
        await dispatcher.DispatchAsync(new GatedJob { WaitsForRelease = false }, FastOptions);
        await handler.GatedStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await handler.UngatedCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        handler.Release.TrySetResult();
        await worker.StopAsync(CancellationToken.None);
        await provider.DisposeAsync();
    }

    [Fact]
    public async Task DispatchAsync_WhenEveryConsumerIsBusy_WaitsForOneToFinish()
    {
        var handler = new GatedHandler();
        var (provider, worker, dispatcher) = await StartAsync(
            handler,
            maxConcurrentJobs: 1,
            CancellationToken.None
        );

        await dispatcher.DispatchAsync(new GatedJob { WaitsForRelease = true }, FastOptions);
        await dispatcher.DispatchAsync(new GatedJob { WaitsForRelease = false }, FastOptions);
        await handler.GatedStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // A short wait that a worker without a limit would not survive.
        await Assert.ThrowsAsync<TimeoutException>(() =>
            handler.UngatedCompleted.Task.WaitAsync(TimeSpan.FromMilliseconds(250))
        );

        handler.Release.TrySetResult();
        await handler.UngatedCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await worker.StopAsync(CancellationToken.None);
        await provider.DisposeAsync();
    }

    [Fact]
    public async Task DispatchAsync_WhenAHandlerTimesOut_RetriesTheJob()
    {
        var handler = new FailsFirstAttemptHandler(
            new TaskCanceledException("The request timed out.")
        );
        var (provider, worker, dispatcher) = await StartAsync(
            handler,
            maxConcurrentJobs: null,
            CancellationToken.None
        );

        await dispatcher.DispatchAsync(new RecordingJob { Name = "value" }, FastOptions);
        await handler.Retried.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await worker.StopAsync(CancellationToken.None);
        await provider.DisposeAsync();

        Assert.Equal([1, 2], handler.Attempts);
    }

    [Fact]
    public async Task DispatchAsync_WhenTwoHandlersFail_RetriesTheJobOnce()
    {
        var first = new FailsFirstAttemptHandler(new InvalidOperationException("first"));
        var second = new FailsFirstAttemptHandler(new InvalidOperationException("second"));
        var (provider, worker, dispatcher) = await StartAsync<RecordingJob>(
            [first, second],
            maxConcurrentJobs: null,
            CancellationToken.None
        );

        await dispatcher.DispatchAsync(new RecordingJob { Name = "value" }, FastOptions);
        await first.Retried.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await second.Retried.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // A second retry of the same attempt would arrive within the 5 ms back-off.
        await Task.Delay(TimeSpan.FromMilliseconds(250));

        await worker.StopAsync(CancellationToken.None);
        await provider.DisposeAsync();

        Assert.Equal([1, 2], first.Attempts);
        Assert.Equal([1, 2], second.Attempts);
    }

    [Fact]
    public async Task DispatchAsync_WhenAHandlerCannotBeResolved_RetriesTheJob()
    {
        var handler = new RecordingHandler(throwTimes: 0);
        var resolutions = 0;
        var (provider, worker, dispatcher) = await StartAsync(
            serviceCollection =>
                serviceCollection.AddScoped<IDispatchJobHandler<RecordingJob>>(_ =>
                    Interlocked.Increment(ref resolutions) == 1
                        ? throw new InvalidOperationException("The handler cannot be resolved.")
                        : handler
                ),
            maxConcurrentJobs: 1,
            CancellationToken.None
        );

        await dispatcher.DispatchAsync(new RecordingJob { Name = "value" }, FastOptions);
        await handler.Succeeded.WaitAsync(TimeSpan.FromSeconds(5));

        await worker.StopAsync(CancellationToken.None);
        await provider.DisposeAsync();

        // The first attempt failed before any handler ran, and the only consumer survived to run the retry.
        Assert.Equal([2], handler.Attempts.Select(x => x.Attempt));
    }

    [Fact]
    public async Task DispatchAsync_WhenAnAttemptOutlivesItsKindsTimeout_CancelsAndRetriesIt()
    {
        var handler = new SlowFirstAttemptHandler();
        var (provider, worker, dispatcher) = await StartAsync(
            handler,
            maxConcurrentJobs: null,
            CancellationToken.None
        );

        await dispatcher.DispatchAsync(new SlowJob(), FastOptions);
        await handler.Retried.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await worker.StopAsync(CancellationToken.None);
        await provider.DisposeAsync();

        Assert.Equal([1, 2], handler.Attempts);
    }

    [Fact]
    public async Task DispatchAsync_WhenNoKindNamesTheJobType_Throws()
    {
        var handler = new RecordingHandler(throwTimes: 0);
        var (provider, worker, dispatcher) = await StartAsync(
            handler,
            maxConcurrentJobs: null,
            CancellationToken.None
        );

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await dispatcher.DispatchAsync(new UnregisteredJob(), FastOptions)
        );

        await worker.StopAsync(CancellationToken.None);
        await provider.DisposeAsync();

        Assert.Contains(nameof(UnregisteredJob), exception.Message, StringComparison.Ordinal);
        Assert.Empty(handler.Attempts);
    }

    #endregion

    #region DispatchAsync In A Unit Of Work Tests

    [Fact]
    public async Task DispatchAsync_InAUnitOfWork_RunsTheJobOnlyOnceTheSaveCommits()
    {
        var handler = new RecordingHandler(throwTimes: 0);
        var (provider, worker, dispatcher) = await StartAsync(
            handler,
            maxConcurrentJobs: null,
            CancellationToken.None
        );
        var unitOfWork = new FakeUnitOfWork();

        await dispatcher.DispatchAsync(
            unitOfWork,
            new RecordingJob { Name = "value" },
            FastOptions,
            CancellationToken.None
        );

        // A short wait in which a job queued before the save would run.
        await Assert.ThrowsAsync<TimeoutException>(() =>
            handler.Succeeded.WaitAsync(TimeSpan.FromMilliseconds(250))
        );

        await unitOfWork.SaveChangesAsync(CancellationToken.None);
        await handler.Succeeded.WaitAsync(TimeSpan.FromSeconds(5));

        await worker.StopAsync(CancellationToken.None);
        await provider.DisposeAsync();

        Assert.Single(handler.Attempts);
    }

    [Fact]
    public async Task DispatchAsync_InAUnitOfWorkThatNeverSaves_RunsNothing()
    {
        var handler = new RecordingHandler(throwTimes: 0);
        var (provider, worker, dispatcher) = await StartAsync(
            handler,
            maxConcurrentJobs: null,
            CancellationToken.None
        );
        var unitOfWork = new FakeUnitOfWork();

        await dispatcher.DispatchAsync(
            unitOfWork,
            new RecordingJob { Name = "value" },
            FastOptions,
            CancellationToken.None
        );
        await unitOfWork.DisposeAsync();
        await Task.Delay(TimeSpan.FromMilliseconds(250));

        await worker.StopAsync(CancellationToken.None);
        await provider.DisposeAsync();

        Assert.Empty(handler.Attempts);
    }

    [Fact]
    public async Task DispatchAsync_InAUnitOfWork_WhenNoKindNamesTheJobType_ThrowsBeforeTheSave()
    {
        var handler = new RecordingHandler(throwTimes: 0);
        var (provider, worker, dispatcher) = await StartAsync(
            handler,
            maxConcurrentJobs: null,
            CancellationToken.None
        );
        var unitOfWork = new FakeUnitOfWork();

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await dispatcher.DispatchAsync(
                unitOfWork,
                new UnregisteredJob(),
                FastOptions,
                CancellationToken.None
            )
        );

        await worker.StopAsync(CancellationToken.None);
        await provider.DisposeAsync();

        Assert.Empty(handler.Attempts);
    }

    #endregion
}
