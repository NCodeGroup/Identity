// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NCode.Identity.Dispatch.InProcess;
using NCode.Identity.Dispatch.Options;
using Xunit;

namespace NCode.Identity.Dispatch;

public class DispatchRegistrationTests
{
    private sealed record SampleJob : IDispatchJob;

    private sealed class SampleHandler : IDispatchJobHandler<SampleJob>
    {
        public ValueTask HandleAsync(
            SampleJob job,
            DispatchContext context,
            CancellationToken cancellationToken
        ) => ValueTask.CompletedTask;
    }

    #region AddInProcessJobDispatcher Tests

    [Fact]
    public async Task AddInProcessJobDispatcher_RegistersTheDefaultAdapterAndWorker()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLogging();
        serviceCollection.AddSingleton<IHostApplicationLifetime, FakeLifetime>();

        serviceCollection.AddDispatchServices().AddInProcessJobDispatcher();

        await using var provider = serviceCollection.BuildServiceProvider();

        Assert.IsType<DefaultInProcessJobDispatcher>(provider.GetRequiredService<IJobDispatcher>());
        Assert.Single(provider.GetServices<IHostedService>().OfType<JobDispatchWorker>());
    }

    [Fact]
    public async Task AddInProcessJobDispatcher_WhenCustomDispatcherRegisteredFirst_KeepsCustomAdapter()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLogging();
        serviceCollection.AddSingleton<IHostApplicationLifetime, FakeLifetime>();
        serviceCollection.AddSingleton<IJobDispatcher, CustomDispatcher>();

        serviceCollection.AddDispatchServices().AddInProcessJobDispatcher();

        await using var provider = serviceCollection.BuildServiceProvider();

        Assert.IsType<CustomDispatcher>(provider.GetRequiredService<IJobDispatcher>());
    }

    [Fact]
    public async Task AddInProcessJobDispatcher_WhenConfigured_AppliesTheOptions()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLogging();
        serviceCollection.AddSingleton<IHostApplicationLifetime, FakeLifetime>();

        serviceCollection
            .AddDispatchServices()
            .AddInProcessJobDispatcher(options =>
            {
                options.QueueCapacity = 7;
                options.MaxConcurrentJobs = 3;
                options.FullMode = BoundedChannelFullMode.DropOldest;
            });

        await using var provider = serviceCollection.BuildServiceProvider();

        var options = provider.GetRequiredService<IOptions<InProcessJobDispatcherOptions>>().Value;
        Assert.Equal(7, options.QueueCapacity);
        Assert.Equal(3, options.MaxConcurrentJobs);
        Assert.Equal(BoundedChannelFullMode.DropOldest, options.FullMode);
    }

    [Fact]
    public async Task AddInProcessJobDispatcher_ByDefault_RunsSixteenJobsAtOnce()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLogging();
        serviceCollection.AddSingleton<IHostApplicationLifetime, FakeLifetime>();

        serviceCollection.AddDispatchServices().AddInProcessJobDispatcher();

        await using var provider = serviceCollection.BuildServiceProvider();

        var options = provider.GetRequiredService<IOptions<InProcessJobDispatcherOptions>>().Value;
        Assert.Equal(16, options.MaxConcurrentJobs);
    }

    [Fact]
    public async Task AddInProcessJobDispatcher_WhenMaxConcurrentJobsIsZero_RefusesTheOptions()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLogging();
        serviceCollection.AddSingleton<IHostApplicationLifetime, FakeLifetime>();

        serviceCollection
            .AddDispatchServices()
            .AddInProcessJobDispatcher(options => options.MaxConcurrentJobs = 0);

        await using var provider = serviceCollection.BuildServiceProvider();

        var optionsAccessor = provider.GetRequiredService<
            IOptions<InProcessJobDispatcherOptions>
        >();
        var exception = Assert.Throws<OptionsValidationException>(() => optionsAccessor.Value);
        Assert.Contains("MaxConcurrentJobs", exception.Message, StringComparison.Ordinal);
    }

    #endregion

    #region AddDispatchJobHandler Tests

    [Fact]
    public async Task AddDispatchJobHandler_RegistersTheHandlerForItsJobType()
    {
        var serviceCollection = new ServiceCollection();

        serviceCollection.AddDispatchServices().AddDispatchJobHandler<SampleJob, SampleHandler>();

        await using var provider = serviceCollection.BuildServiceProvider();

        Assert.IsType<SampleHandler>(
            Assert.Single(provider.GetServices<IDispatchJobHandler<SampleJob>>())
        );
    }

    #endregion

    private sealed class CustomDispatcher : IJobDispatcher
    {
        public ValueTask DispatchAsync<TJob>(
            TJob job,
            DispatchOptions? options = null,
            CancellationToken cancellationToken = default
        )
            where TJob : class, IDispatchJob => ValueTask.CompletedTask;
    }

    private sealed class FakeLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() { }
    }
}
