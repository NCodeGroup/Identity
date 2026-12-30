// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NCode.Identity.Dispatch.Logging;
using NCode.Identity.Dispatch.Options;
using NCode.Identity.Dispatch.Outbox;
using NCode.Identity.Json;
using NCode.Identity.Persistence.Stores;
using Xunit;

namespace NCode.Identity.Dispatch;

public class OutboxJobDrainerTests
{
    private sealed record SampleJob : IDispatchJob
    {
        public required string Endpoint { get; init; }
    }

    private sealed class SampleHandler : IDispatchJobHandler<SampleJob>
    {
        public ValueTask HandleAsync(
            SampleJob job,
            DispatchContext context,
            CancellationToken cancellationToken
        ) => ValueTask.CompletedTask;
    }

    private sealed class FakeRunner : IDispatchJobRunner
    {
        public Exception? Failure { get; set; }
        public List<DispatchContext> Contexts { get; } = [];

        public ValueTask RunAsync(
            DispatchJobKind kind,
            IDispatchJob job,
            DispatchContext context,
            string? tenantId,
            CancellationToken cancellationToken
        )
        {
            Contexts.Add(context);
            return Failure is null ? ValueTask.CompletedTask : throw Failure;
        }
    }

    private sealed class Fixture
    {
        public Fixture(bool enabled = true, bool registerKind = true)
        {
            var serviceCollection = new ServiceCollection();
            serviceCollection.AddPersistedPayloadSerializer();
            serviceCollection.AddDispatchServices();
            if (registerKind)
            {
                serviceCollection.AddDispatchJobHandler<SampleJob, SampleHandler>("outbox-test");
            }
            Provider = serviceCollection.BuildServiceProvider();

            MockFactory
                .Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(MockUnitOfWork.Object);
            MockUnitOfWork.Setup(x => x.GetStore<IDispatchJobStore>()).Returns(MockStore.Object);
            MockUnitOfWork.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask);

            Options = new DispatchDrainOptions
            {
                Enabled = enabled,
                MaxConcurrentJobs = 4,
                PollInterval = TimeSpan.FromMilliseconds(10),
            };

            Drainer = new OutboxJobDrainer(
                MockFactory.Object,
                Provider.GetRequiredService<IDispatchJobKindRegistry>(),
                Provider.GetRequiredService<IPersistedPayloadSerializer>(),
                MockProtector.Object,
                Runner,
                Microsoft.Extensions.Options.Options.Create(Options),
                TimeProvider.System,
                NullLogger<OutboxJobDrainer>.Instance
            );
        }

        public ServiceProvider Provider { get; }
        public DispatchDrainOptions Options { get; }
        public Guid JobId { get; } = Guid.NewGuid();
        public Guid ClaimToken { get; } = Guid.NewGuid();
        public FakeRunner Runner { get; } = new();
        public Mock<IStoreManagerFactory> MockFactory { get; } = new(MockBehavior.Strict);
        public Mock<IStoreManager> MockUnitOfWork { get; } = new(MockBehavior.Strict);
        public Mock<IDispatchJobStore> MockStore { get; } = new(MockBehavior.Strict);
        public Mock<IDispatchPayloadProtector> MockProtector { get; } = new(MockBehavior.Strict);
        public OutboxJobDrainer Drainer { get; }

        public void SetupClaim(int attempt, DispatchOptions? options = null)
        {
            var record = new DispatchJobRecord
            {
                Id = JobId,
                Kind = "outbox-test",
                TenantId = "tenant-a",
                ProtectedPayload = "protected-payload",
                Options = options ?? new DispatchOptions { MaxAttempts = 3 },
                DueWhen = DateTimeOffset.UnixEpoch,
                CreatedWhen = DateTimeOffset.UnixEpoch,
            };
            var claimed = new ClaimedDispatchJob
            {
                Job = record,
                Attempt = attempt,
                ClaimToken = ClaimToken,
            };
            MockStore
                .Setup(x =>
                    x.ClaimAsync(It.IsAny<DispatchJobClaim>(), It.IsAny<CancellationToken>())
                )
                .ReturnsAsync([claimed]);
        }

        public void SetupUnprotect()
        {
            var registry = Provider.GetRequiredService<IDispatchJobKindRegistry>();
            var serializer = Provider.GetRequiredService<IPersistedPayloadSerializer>();
            var kind = registry.GetKind(typeof(SampleJob));
            var payload = kind.Serialize(
                new SampleJob { Endpoint = "https://example.test" },
                serializer
            );
            MockProtector
                .Setup(x =>
                    x.UnprotectAsync(
                        "tenant-a",
                        JobId,
                        "protected-payload",
                        It.IsAny<CancellationToken>()
                    )
                )
                .ReturnsAsync(payload);
        }
    }

    #region DrainOnceAsync Tests

    [Fact]
    public async Task DrainOnceAsync_WhenTheJobSucceeds_CompletesIt()
    {
        var fixture = new Fixture();
        await using var provider = fixture.Provider;
        fixture.SetupClaim(attempt: 1);
        fixture.SetupUnprotect();
        fixture
            .MockStore.Setup(x =>
                x.CompleteAsync(fixture.JobId, fixture.ClaimToken, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(true);

        var count = await fixture.Drainer.DrainOnceAsync(CancellationToken.None);

        Assert.Equal(1, count);
        var context = Assert.Single(fixture.Runner.Contexts);
        Assert.Equal(fixture.JobId, context.DispatchId);
        Assert.Equal(1, context.Attempt);
        Assert.Equal(3, context.MaxAttempts);
        fixture.MockStore.Verify(
            x => x.CompleteAsync(fixture.JobId, fixture.ClaimToken, It.IsAny<CancellationToken>()),
            Times.Once
        );
    }

    [Fact]
    public async Task DrainOnceAsync_WhenTheJobFailsWithAttemptsLeft_RetriesItWithinTheBackoff()
    {
        var fixture = new Fixture();
        await using var provider = fixture.Provider;
        var options = new DispatchOptions { MaxAttempts = 3 };
        fixture.SetupClaim(attempt: 1, options);
        fixture.SetupUnprotect();
        fixture.Runner.Failure = new InvalidOperationException("boom");
        TimeSpan delay = default;
        DispatchJobFailure? failure = null;
        fixture
            .MockStore.Setup(x =>
                x.RetryAsync(
                    fixture.JobId,
                    fixture.ClaimToken,
                    It.IsAny<TimeSpan>(),
                    It.IsAny<DispatchJobFailure>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<Guid, Guid, TimeSpan, DispatchJobFailure, CancellationToken>(
                (_, _, d, f, _) =>
                {
                    delay = d;
                    failure = f;
                }
            )
            .ReturnsAsync(true);

        await fixture.Drainer.DrainOnceAsync(CancellationToken.None);

        var ceiling = DispatchBackoff.ComputeCeiling(options, 1);
        Assert.InRange(delay, TimeSpan.Zero, ceiling);
        Assert.NotNull(failure);
        Assert.Equal(typeof(InvalidOperationException).FullName, failure.ExceptionType);
        Assert.Equal(EventIds.OutboxJobFailed, failure.EventId);
    }

    [Fact]
    public async Task DrainOnceAsync_WhenTheLastAttemptFails_ParksIt()
    {
        var fixture = new Fixture();
        await using var provider = fixture.Provider;
        fixture.SetupClaim(attempt: 3);
        fixture.SetupUnprotect();
        fixture.Runner.Failure = new InvalidOperationException("boom");
        DispatchJobFailure? failure = null;
        fixture
            .MockStore.Setup(x =>
                x.ParkAsync(
                    fixture.JobId,
                    fixture.ClaimToken,
                    It.IsAny<DispatchJobFailure>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<Guid, Guid, DispatchJobFailure, CancellationToken>(
                (_, _, f, _) => failure = f
            )
            .ReturnsAsync(true);

        await fixture.Drainer.DrainOnceAsync(CancellationToken.None);

        Assert.NotNull(failure);
        Assert.Equal(EventIds.OutboxJobParked, failure.EventId);
    }

    [Fact]
    public async Task DrainOnceAsync_WhenThePayloadDoesNotUnprotect_ParksItWithoutRunningIt()
    {
        var fixture = new Fixture();
        await using var provider = fixture.Provider;
        fixture.SetupClaim(attempt: 1);
        fixture
            .MockProtector.Setup(x =>
                x.UnprotectAsync(
                    "tenant-a",
                    fixture.JobId,
                    "protected-payload",
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new CryptographicException("bad key"));
        DispatchJobFailure? failure = null;
        fixture
            .MockStore.Setup(x =>
                x.ParkAsync(
                    fixture.JobId,
                    fixture.ClaimToken,
                    It.IsAny<DispatchJobFailure>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<Guid, Guid, DispatchJobFailure, CancellationToken>(
                (_, _, f, _) => failure = f
            )
            .ReturnsAsync(true);

        await fixture.Drainer.DrainOnceAsync(CancellationToken.None);

        Assert.Empty(fixture.Runner.Contexts);
        Assert.NotNull(failure);
        Assert.Equal(typeof(CryptographicException).FullName, failure.ExceptionType);
        Assert.Equal(EventIds.OutboxJobPayloadUnreadable, failure.EventId);
    }

    [Fact]
    public async Task DrainOnceAsync_WhenTheClaimIsPastItsLastAttempt_ParksItWithoutRunningIt()
    {
        var fixture = new Fixture();
        await using var provider = fixture.Provider;
        fixture.SetupClaim(attempt: 4);
        DispatchJobFailure? failure = null;
        fixture
            .MockStore.Setup(x =>
                x.ParkAsync(
                    fixture.JobId,
                    fixture.ClaimToken,
                    It.IsAny<DispatchJobFailure>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<Guid, Guid, DispatchJobFailure, CancellationToken>(
                (_, _, f, _) => failure = f
            )
            .ReturnsAsync(true);

        await fixture.Drainer.DrainOnceAsync(CancellationToken.None);

        Assert.Empty(fixture.Runner.Contexts);
        Assert.NotNull(failure);
        Assert.Equal(EventIds.OutboxJobParked, failure.EventId);
    }

    [Fact]
    public async Task DrainOnceAsync_Always_ClaimsOnlyRegisteredKinds()
    {
        var fixture = new Fixture();
        await using var provider = fixture.Provider;
        DispatchJobClaim? claim = null;
        fixture
            .MockStore.Setup(x =>
                x.ClaimAsync(It.IsAny<DispatchJobClaim>(), It.IsAny<CancellationToken>())
            )
            .Callback<DispatchJobClaim, CancellationToken>((c, _) => claim = c)
            .ReturnsAsync([]);

        var count = await fixture.Drainer.DrainOnceAsync(CancellationToken.None);

        Assert.Equal(0, count);
        Assert.NotNull(claim);
        Assert.Equal(["outbox-test"], claim.Kinds);
        Assert.Equal(fixture.Options.MaxConcurrentJobs, claim.Limit);
        Assert.Equal(fixture.Options.ClaimDuration, claim.Duration);
        Assert.InRange(claim.Owner.Length, 1, DispatchJobClaim.MaxOwnerLength);
    }

    [Fact]
    public async Task DrainOnceAsync_WhenNoKindIsRegistered_ClaimsNothing()
    {
        var fixture = new Fixture(registerKind: false);
        await using var provider = fixture.Provider;

        var count = await fixture.Drainer.DrainOnceAsync(CancellationToken.None);

        Assert.Equal(0, count);
        fixture.MockFactory.Verify(x => x.CreateAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    #endregion

    #region ExecuteAsync Tests

    [Fact]
    public async Task ExecuteAsync_WhenNotEnabled_ClaimsNothing()
    {
        var fixture = new Fixture(enabled: false);
        await using var provider = fixture.Provider;

        await fixture.Drainer.StartAsync(CancellationToken.None);
        await fixture.Drainer.StopAsync(CancellationToken.None);

        fixture.MockFactory.Verify(x => x.CreateAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    #endregion
}
