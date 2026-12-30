// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NCode.Identity.Dispatch.Outbox;
using Xunit;

namespace NCode.Identity.Dispatch;

public class DefaultDispatchJobRunnerTests
{
    private sealed record SampleJob : IDispatchJob;

    private sealed record FailingJob : IDispatchJob;

    private sealed record ImmediateFailingJob : IDispatchJob;

    private sealed record UnhandledJob : IDispatchJob;

    private sealed class Recorder
    {
        public List<string> Events { get; } = [];
    }

    private sealed class SampleHandler(Recorder recorder) : IDispatchJobHandler<SampleJob>
    {
        public ValueTask HandleAsync(
            SampleJob job,
            DispatchContext context,
            CancellationToken cancellationToken
        )
        {
            recorder.Events.Add("handled");
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FailingHandler : IDispatchJobHandler<FailingJob>
    {
        public async ValueTask HandleAsync(
            FailingJob job,
            DispatchContext context,
            CancellationToken cancellationToken
        )
        {
            await Task.Yield();
            throw new InvalidOperationException("The handler failed.");
        }
    }

    private sealed class ImmediateFailingHandler : IDispatchJobHandler<ImmediateFailingJob>
    {
        public ValueTask HandleAsync(
            ImmediateFailingJob job,
            DispatchContext context,
            CancellationToken cancellationToken
        ) => throw new InvalidOperationException("The handler failed at once.");
    }

    private sealed class RecordingOwnerContext(Recorder recorder) : IDispatchJobOwnerContext
    {
        public string? CurrentTenantId => null;

        public IDisposable BeginScope(string? tenantId)
        {
            recorder.Events.Add($"begin:{tenantId}");
            return new Scope(recorder);
        }

        private sealed class Scope(Recorder recorder) : IDisposable
        {
            public void Dispose() => recorder.Events.Add("end");
        }
    }

    private sealed class Fixture
    {
        public Fixture()
        {
            var serviceCollection = new ServiceCollection();
            serviceCollection.AddLogging();
            serviceCollection.AddSingleton(Recorder);
            serviceCollection.AddDispatchServices();
            serviceCollection.AddDispatchJobHandler<SampleJob, SampleHandler>("sample-delivery");
            serviceCollection.AddDispatchJobHandler<FailingJob, FailingHandler>("failing-delivery");
            serviceCollection.AddDispatchJobHandler<ImmediateFailingJob, ImmediateFailingHandler>(
                "immediate-failing-delivery"
            );
            serviceCollection.AddDispatchJobKind<UnhandledJob>("unhandled-delivery");
            Provider = serviceCollection.BuildServiceProvider();

            Runner = new DefaultDispatchJobRunner(
                Provider.GetRequiredService<IServiceScopeFactory>(),
                Provider.GetRequiredService<IServiceProviderIsService>(),
                new RecordingOwnerContext(Recorder),
                Provider.GetRequiredService<ILogger<DefaultDispatchJobRunner>>()
            );
        }

        public ServiceProvider Provider { get; }
        public Recorder Recorder { get; } = new();
        public DefaultDispatchJobRunner Runner { get; }

        public DispatchJobKind GetKind<TJob>()
            where TJob : IDispatchJob =>
            Provider.GetRequiredService<IDispatchJobKindRegistry>().GetKind(typeof(TJob));

        public static DispatchContext CreateContext() =>
            new()
            {
                DispatchId = Guid.NewGuid(),
                Attempt = 1,
                MaxAttempts = 3,
            };
    }

    #region CanRun Tests

    [Fact]
    public void CanRun_WhenTheKindHasAHandler_ReturnsTrue()
    {
        var fixture = new Fixture();

        var result = fixture.Runner.CanRun(fixture.GetKind<SampleJob>());

        Assert.True(result);
    }

    [Fact]
    public void CanRun_WhenTheKindHasNoHandler_ReturnsFalse()
    {
        var fixture = new Fixture();

        var result = fixture.Runner.CanRun(fixture.GetKind<UnhandledJob>());

        Assert.False(result);
    }

    #endregion

    #region RunAsync Tests

    [Fact]
    public async Task RunAsync_WhenTheKindHasNoHandler_ThrowsWithoutBeginningTheOwnerScope()
    {
        var fixture = new Fixture();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await fixture.Runner.RunAsync(
                fixture.GetKind<UnhandledJob>(),
                new UnhandledJob(),
                Fixture.CreateContext(),
                "tenant-a",
                CancellationToken.None
            )
        );

        Assert.Contains("'unhandled-delivery'", exception.Message);
        Assert.Empty(fixture.Recorder.Events);
    }

    [Fact]
    public async Task RunAsync_WhenTheHandlerSucceeds_RunsItUnderTheOwnerScope()
    {
        var fixture = new Fixture();

        await fixture.Runner.RunAsync(
            fixture.GetKind<SampleJob>(),
            new SampleJob(),
            Fixture.CreateContext(),
            "tenant-a",
            CancellationToken.None
        );

        Assert.Equal(["begin:tenant-a", "handled", "end"], fixture.Recorder.Events);
    }

    [Fact]
    public async Task RunAsync_WhenAHandlerThrows_ThrowsItsException()
    {
        var fixture = new Fixture();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await fixture.Runner.RunAsync(
                fixture.GetKind<FailingJob>(),
                new FailingJob(),
                Fixture.CreateContext(),
                "tenant-a",
                CancellationToken.None
            )
        );

        Assert.Equal("The handler failed.", exception.Message);
        Assert.Equal(["begin:tenant-a", "end"], fixture.Recorder.Events);
    }

    [Fact]
    public async Task RunAsync_WhenAHandlerThrowsBeforeItReturns_ThrowsItsExceptionUnwrapped()
    {
        var fixture = new Fixture();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await fixture.Runner.RunAsync(
                fixture.GetKind<ImmediateFailingJob>(),
                new ImmediateFailingJob(),
                Fixture.CreateContext(),
                "tenant-a",
                CancellationToken.None
            )
        );

        Assert.Equal("The handler failed at once.", exception.Message);
    }

    #endregion
}
