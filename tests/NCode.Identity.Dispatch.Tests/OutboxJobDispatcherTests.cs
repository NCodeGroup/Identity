// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Identity.Dispatch.Outbox;
using NCode.Identity.Json;
using NCode.Identity.Persistence;
using NCode.Identity.Persistence.Stores;
using Xunit;

namespace NCode.Identity.Dispatch;

public class OutboxJobDispatcherTests : BaseTests, IAsyncLifetime
{
    private const string KindName = "sample-delivery";
    private const string TenantId = "tenant-a";
    private const string ProtectedPayload = "protected-payload";

    private static DateTimeOffset Now { get; } = new(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);

    private sealed record SampleJob : IDispatchJob
    {
        public required string Endpoint { get; init; }
    }

    private sealed record UnregisteredJob : IDispatchJob;

    private sealed class SampleHandler : IDispatchJobHandler<SampleJob>
    {
        public ValueTask HandleAsync(
            SampleJob job,
            DispatchContext context,
            CancellationToken cancellationToken
        ) => ValueTask.CompletedTask;
    }

    public OutboxJobDispatcherTests()
    {
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddPersistedPayloadSerializer();
        serviceCollection.AddDispatchServices();
        serviceCollection.AddDispatchJobHandler<SampleJob, SampleHandler>(KindName);
        Provider = serviceCollection.BuildServiceProvider();
        var kindRegistry = Provider.GetRequiredService<IDispatchJobKindRegistry>();
        var payloadSerializer = Provider.GetRequiredService<IPersistedPayloadSerializer>();

        MockFactory = CreateStrictMock<IStoreManagerFactory>();
        MockUnitOfWork = CreateStrictMock<IStoreManager>();
        MockStore = CreateStrictMock<IDispatchJobStore>();
        MockProtector = CreateStrictMock<IDispatchPayloadProtector>();
        MockOwnerContext = CreateStrictMock<IDispatchJobOwnerContext>();
        MockKeyGenerator = CreateStrictMock<ISurrogateKeyGenerator>();

        Dispatcher = new OutboxJobDispatcher(
            MockFactory.Object,
            kindRegistry,
            payloadSerializer,
            MockProtector.Object,
            MockOwnerContext.Object,
            MockKeyGenerator.Object,
            Time
        );
    }

    private ServiceProvider Provider { get; }
    private Guid JobId { get; } = Guid.NewGuid();
    private FakeTimeProvider Time { get; } = new(Now);
    private Mock<IStoreManagerFactory> MockFactory { get; }
    private Mock<IStoreManager> MockUnitOfWork { get; }
    private Mock<IDispatchJobStore> MockStore { get; }
    private Mock<IDispatchPayloadProtector> MockProtector { get; }
    private Mock<IDispatchJobOwnerContext> MockOwnerContext { get; }
    private Mock<ISurrogateKeyGenerator> MockKeyGenerator { get; }
    private OutboxJobDispatcher Dispatcher { get; }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await Provider.DisposeAsync();

    private List<DispatchJobRecord> SetupEnlistment()
    {
        List<DispatchJobRecord> added = [];
        MockKeyGenerator.Setup(x => x.CreateKey()).Returns(JobId).Verifiable();
        MockOwnerContext.SetupGet(x => x.CurrentTenantId).Returns(TenantId).Verifiable();
        MockProtector
            .Setup(x =>
                x.ProtectAsync(
                    TenantId,
                    JobId,
                    It.IsAny<JsonElement>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(ProtectedPayload)
            .Verifiable();
        MockUnitOfWork
            .Setup(x => x.GetStore<IDispatchJobStore>())
            .Returns(MockStore.Object)
            .Verifiable();
        MockStore
            .Setup(x => x.AddAsync(It.IsAny<DispatchJobRecord>(), It.IsAny<CancellationToken>()))
            .Callback<DispatchJobRecord, CancellationToken>((job, _) => added.Add(job))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        return added;
    }

    #region DispatchAsync Tests

    [Fact]
    public async Task DispatchAsync_InAUnitOfWork_AddsTheProtectedJobToItsStore()
    {
        var added = SetupEnlistment();
        var options = new DispatchOptions { Delay = TimeSpan.FromMinutes(5) };
        var job = new SampleJob { Endpoint = "https://example.test" };
        var dueWhen = Now.AddMinutes(5);

        await Dispatcher.DispatchAsync(MockUnitOfWork.Object, job, options, CancellationToken.None);

        var record = Assert.Single(added);
        Assert.Equal(JobId, record.Id);
        Assert.Equal(KindName, record.Kind);
        Assert.Equal(TenantId, record.TenantId);
        Assert.Equal(ProtectedPayload, record.ProtectedPayload);
        Assert.Same(options, record.Options);
        Assert.Equal(dueWhen, record.DueWhen);
        Assert.Equal(Now, record.CreatedWhen);
    }

    [Fact]
    public async Task DispatchAsync_Alone_SavesAUnitOfWorkOfItsOwn()
    {
        var added = SetupEnlistment();
        MockFactory
            .Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(MockUnitOfWork.Object)
            .Verifiable();
        MockUnitOfWork
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Once);
        MockUnitOfWork
            .Setup(x => x.DisposeAsync())
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Once);
        var job = new SampleJob { Endpoint = "https://example.test" };

        await Dispatcher.DispatchAsync(job);

        var record = Assert.Single(added);
        Assert.Equal(Now, record.DueWhen);
        Assert.Same(DispatchOptions.Default, record.Options);
    }

    [Fact]
    public async Task DispatchAsync_WhenNoKindNamesTheJob_Throws()
    {
        var job = new UnregisteredJob();

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Dispatcher.DispatchAsync(MockUnitOfWork.Object, job, null, CancellationToken.None)
        );
    }

    #endregion
}
