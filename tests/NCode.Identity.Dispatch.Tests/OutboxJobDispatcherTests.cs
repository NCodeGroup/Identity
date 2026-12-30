// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using NCode.Identity.Dispatch.Outbox;
using NCode.Identity.Json;
using NCode.Identity.Persistence;
using NCode.Identity.Persistence.Stores;
using Xunit;

namespace NCode.Identity.Dispatch;

public class OutboxJobDispatcherTests
{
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

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Fixture
    {
        public Fixture()
        {
            var serviceCollection = new ServiceCollection();
            serviceCollection.AddPersistedPayloadSerializer();
            serviceCollection.AddDispatchServices();
            serviceCollection.AddDispatchJobHandler<SampleJob, SampleHandler>("sample-delivery");
            Provider = serviceCollection.BuildServiceProvider();

            Dispatcher = new OutboxJobDispatcher(
                MockFactory.Object,
                Provider.GetRequiredService<IDispatchJobKindRegistry>(),
                Provider.GetRequiredService<IPersistedPayloadSerializer>(),
                MockProtector.Object,
                MockOwnerContext.Object,
                MockKeyGenerator.Object,
                new FixedTimeProvider(Now)
            );
        }

        public ServiceProvider Provider { get; }
        public Guid JobId { get; } = Guid.NewGuid();
        public Mock<IStoreManagerFactory> MockFactory { get; } = new(MockBehavior.Strict);
        public Mock<IStoreManager> MockUnitOfWork { get; } = new(MockBehavior.Strict);
        public Mock<IDispatchJobStore> MockStore { get; } = new(MockBehavior.Strict);
        public Mock<IDispatchPayloadProtector> MockProtector { get; } = new(MockBehavior.Strict);
        public Mock<IDispatchJobOwnerContext> MockOwnerContext { get; } = new(MockBehavior.Strict);
        public Mock<ISurrogateKeyGenerator> MockKeyGenerator { get; } = new(MockBehavior.Strict);
        public OutboxJobDispatcher Dispatcher { get; }

        public void SetupEnlistment(DispatchJobRecord[] added)
        {
            MockKeyGenerator.Setup(x => x.CreateKey()).Returns(JobId);
            MockOwnerContext.SetupGet(x => x.CurrentTenantId).Returns("tenant-a");
            MockProtector
                .Setup(x =>
                    x.ProtectAsync(
                        "tenant-a",
                        JobId,
                        It.IsAny<JsonElement>(),
                        It.IsAny<CancellationToken>()
                    )
                )
                .ReturnsAsync("protected-payload");
            MockUnitOfWork.Setup(x => x.GetStore<IDispatchJobStore>()).Returns(MockStore.Object);
            MockStore
                .Setup(x =>
                    x.AddAsync(It.IsAny<DispatchJobRecord>(), It.IsAny<CancellationToken>())
                )
                .Callback<DispatchJobRecord, CancellationToken>((job, _) => added[0] = job)
                .Returns(ValueTask.CompletedTask);
        }
    }

    #region DispatchAsync Tests

    [Fact]
    public async Task DispatchAsync_InAUnitOfWork_AddsTheProtectedJobToItsStore()
    {
        var fixture = new Fixture();
        await using var provider = fixture.Provider;
        var added = new DispatchJobRecord[1];
        fixture.SetupEnlistment(added);
        var options = new DispatchOptions { Delay = TimeSpan.FromMinutes(5) };
        var job = new SampleJob { Endpoint = "https://example.test" };

        await fixture.Dispatcher.DispatchAsync(
            fixture.MockUnitOfWork.Object,
            job,
            options,
            CancellationToken.None
        );

        var record = added[0];
        Assert.Equal(fixture.JobId, record.Id);
        Assert.Equal("sample-delivery", record.Kind);
        Assert.Equal("tenant-a", record.TenantId);
        Assert.Equal("protected-payload", record.ProtectedPayload);
        Assert.Same(options, record.Options);
        Assert.Equal(Now.AddMinutes(5), record.DueWhen);
        Assert.Equal(Now, record.CreatedWhen);
        fixture.MockStore.Verify(
            x => x.AddAsync(It.IsAny<DispatchJobRecord>(), It.IsAny<CancellationToken>()),
            Times.Once
        );
    }

    [Fact]
    public async Task DispatchAsync_Alone_SavesAUnitOfWorkOfItsOwn()
    {
        var fixture = new Fixture();
        await using var provider = fixture.Provider;
        var added = new DispatchJobRecord[1];
        fixture.SetupEnlistment(added);
        fixture
            .MockFactory.Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(fixture.MockUnitOfWork.Object);
        fixture
            .MockUnitOfWork.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask);
        fixture.MockUnitOfWork.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask);
        var job = new SampleJob { Endpoint = "https://example.test" };

        await fixture.Dispatcher.DispatchAsync(job);

        var record = added[0];
        Assert.Equal(Now, record.DueWhen);
        Assert.Same(DispatchOptions.Default, record.Options);
        fixture.MockUnitOfWork.Verify(
            x => x.SaveChangesAsync(It.IsAny<CancellationToken>()),
            Times.Once
        );
        fixture.MockUnitOfWork.Verify(x => x.DisposeAsync(), Times.Once);
    }

    [Fact]
    public async Task DispatchAsync_WhenNoKindNamesTheJob_Throws()
    {
        var fixture = new Fixture();
        await using var provider = fixture.Provider;
        var job = new UnregisteredJob();

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await fixture.Dispatcher.DispatchAsync(
                fixture.MockUnitOfWork.Object,
                job,
                null,
                CancellationToken.None
            )
        );

        fixture.MockStore.VerifyNoOtherCalls();
        fixture.MockUnitOfWork.VerifyNoOtherCalls();
    }

    #endregion
}
