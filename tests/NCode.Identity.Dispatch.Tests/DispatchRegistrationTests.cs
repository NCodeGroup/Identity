// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NCode.Identity.Dispatch.InProcess;
using NCode.Identity.Dispatch.Options;
using NCode.Identity.Dispatch.Outbox;
using NCode.Identity.Persistence.Stores;
using Xunit;

namespace NCode.Identity.Dispatch;

public class DispatchRegistrationTests : BaseTests
{
    private void AddStrictDependencies(IServiceCollection serviceCollection)
    {
        // The registrations resolve these dependencies and call none of them, so a strict mock without a setup stands
        // for each.
        var store = CreateStrictMock<IDispatchJobStore>();
        var factory = CreateStrictMock<IStoreManagerFactory>();
        var protector = CreateStrictMock<IDispatchPayloadProtector>();
        var ownerContext = CreateStrictMock<IDispatchJobOwnerContext>();
        serviceCollection.AddSingleton(store.Object);
        serviceCollection.AddSingleton(factory.Object);
        serviceCollection.AddSingleton(protector.Object);
        serviceCollection.AddSingleton(ownerContext.Object);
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

    #region AddOutboxJobDispatcher Tests

    [Fact]
    public async Task AddOutboxJobDispatcher_WhenTheDependenciesAreRegistered_RegistersTheDispatcherTheRunnerAndTheDrainer()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLogging();
        AddStrictDependencies(serviceCollection);

        serviceCollection.AddDispatchServices().AddOutboxJobDispatcher();

        await using var provider = serviceCollection.BuildServiceProvider();

        Assert.IsType<OutboxJobDispatcher>(provider.GetRequiredService<IJobDispatcher>());
        Assert.IsType<DefaultDispatchJobRunner>(provider.GetRequiredService<IDispatchJobRunner>());
        Assert.Single(provider.GetServices<IHostedService>().OfType<OutboxJobDrainer>());
        Assert.Single(provider.GetServices<IHostedService>().OfType<OutboxBacklogReporter>());
        Assert.Single(provider.GetServices<IHostedService>().OfType<OutboxDeliveredPruneService>());
    }

    [Fact]
    public async Task AddOutboxJobDispatcher_WhenDeliveredRetentionIsZero_RefusesTheOptions()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLogging();
        AddStrictDependencies(serviceCollection);

        serviceCollection
            .AddDispatchServices()
            .AddOutboxJobDispatcher(options => options.DeliveredRetention = TimeSpan.Zero);

        await using var provider = serviceCollection.BuildServiceProvider();

        var optionsAccessor = provider.GetRequiredService<IOptions<DispatchDrainOptions>>();
        var exception = Assert.Throws<OptionsValidationException>(() => optionsAccessor.Value);
        Assert.Contains("DeliveredRetention", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AddOutboxJobDispatcher_WhenCustomDispatcherRegisteredFirst_KeepsCustomAdapter()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLogging();
        AddStrictDependencies(serviceCollection);
        serviceCollection.AddSingleton<IJobDispatcher, CustomDispatcher>();

        serviceCollection.AddDispatchServices().AddOutboxJobDispatcher();

        await using var provider = serviceCollection.BuildServiceProvider();

        Assert.IsType<CustomDispatcher>(provider.GetRequiredService<IJobDispatcher>());
    }

    #endregion

    #region RequireDurableJobDispatcher Tests

    [Fact]
    public async Task RequireDurableJobDispatcher_WhenTheInProcessAdapterIsComposed_FailsToStart()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLogging();
        serviceCollection.AddSingleton<IHostApplicationLifetime, FakeLifetime>();
        serviceCollection.AddDispatchServices().AddInProcessJobDispatcher();
        serviceCollection.RequireDurableJobDispatcher();

        await using var provider = serviceCollection.BuildServiceProvider();

        var validator = provider.GetRequiredService<IStartupValidator>();
        var exception = Assert.Throws<OptionsValidationException>(validator.Validate);
        Assert.Contains("in-process adapter", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RequireDurableJobDispatcher_WhenACustomDispatcherIsComposed_Starts()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLogging();
        serviceCollection.AddSingleton<IJobDispatcher, CustomDispatcher>();
        serviceCollection.RequireDurableJobDispatcher();

        await using var provider = serviceCollection.BuildServiceProvider();

        var validator = provider.GetRequiredService<IStartupValidator>();
        validator.Validate();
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

        public ValueTask DispatchAsync<TJob>(
            IStoreManager unitOfWork,
            TJob job,
            DispatchOptions? options,
            CancellationToken cancellationToken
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
