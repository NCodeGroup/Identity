// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Testing;
using Moq;
using NCode.Coordination;
using NCode.Identity.Bff.Frontends;
using NCode.Identity.Bff.Logging;
using NCode.Identity.Bff.Options;
using NCode.Identity.Bff.Sessions;
using NCode.Identity.Bff.Tests.Coordination;
using NCode.Identity.Bff.Tests.Diagnostics;
using NCode.Identity.Bff.Tests.Frontends;
using Xunit;

namespace NCode.Identity.Bff.Tests.Sessions;

public class BffSessionRetirementTests : BaseTests
{
    private const string RemovedFrontend = "removed";

    private static DateTimeOffset Now { get; } = new(2026, 1, 2, 5, 0, 0, TimeSpan.Zero);

    private static BffSessionClient CurrentClient { get; } =
        new(BffTestFrontends.Name, BffTestFrontends.Authority, BffTestFrontends.ClientId);

    private Mock<IBffSessionStore> Store { get; }
    private Mock<IBffSessionManager> Manager { get; }
    private Mock<ILeaseService> Leases { get; }

    public BffSessionRetirementTests()
    {
        Store = CreateStrictMock<IBffSessionStore>();
        Manager = CreateStrictMock<IBffSessionManager>();
        Leases = CreateStrictMock<ILeaseService>();
    }

    private BffSessionRetirement CreateRetirement(ILogger<BffSessionRetirement>? logger = null) =>
        new(
            BffTestTelemetry.Instrument(Store.Object),
            Manager.Object,
            Leases.Object,
            BffCoordination.CreateHostOptions(),
            logger ?? NullLogger<BffSessionRetirement>.Instance
        );

    private static TimeSpan LeaseDuration { get; } = TimeSpan.FromMinutes(7);

    private static LeaseTerms LeaseTerms { get; } =
        LeaseTerms.ForTimeToLive(new TimeToLive(LeaseDuration));

    private static bool IsLeaseTerms(LeaseTerms terms) =>
        !terms.IsBoundToSession
        && terms.TimeToLive is { } timeToLive
        && timeToLive.Duration == LeaseDuration;

    private static CoordinationKey LeaseKey(string frontend) =>
        BffCoordination.Keyspace.CreateKey("retirement-lease", frontend);

    private static LeaseGrant CreateGrant(string frontend) =>
        new(LeaseKey(frontend), new FencingToken(1), new OwnerToken("owner"), LeaseTerms);

    private static BffFrontendSet CreateSet(Action<BffFrontendOptions>? configure = null) =>
        BffFrontendSet.Create(
            new BffOptions
            {
                Frontends = { [BffTestFrontends.Name] = BffTestFrontends.CreateOptions(configure) },
                SessionRetirement = { LeaseDuration = LeaseDuration },
            },
            []
        );

    private static BffSessionMetadata CreateMetadata(BffSessionClient client) =>
        new()
        {
            Frontend = client.Frontend,
            Authority = client.Authority,
            ClientId = client.ClientId,
            Issuer = client.Authority,
            Subject = "sub-1",
            CreatedAt = Now,
            LastAccessedAt = Now,
            AbsoluteExpiresAt = Now.AddHours(8),
            IdleExpiresAt = Now.AddHours(1),
        };

    private static BffSessionRecord CreateRecord(string key, BffSessionMetadata metadata) =>
        new(key, 1, metadata, new byte[] { 1 });

    private void SetupFindClients(params BffSessionClient[] clients) =>
        Store
            .Setup(x =>
                x.FindClientsAsync(
                    It.IsAny<IReadOnlyCollection<BffSessionClient>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(clients)
            .Verifiable();

    private void SetupFindByClient(BffSessionClient client, params string[] keys) =>
        Store
            .Setup(x => x.FindByClientAsync(client, It.IsAny<CancellationToken>()))
            .ReturnsAsync(keys)
            .Verifiable();

    private void SetupGet(string key, BffSessionRecord? record) =>
        Store
            .Setup(x => x.GetAsync(key, It.IsAny<CancellationToken>()))
            .ReturnsAsync(record)
            .Verifiable();

    private void SetupForget(BffSessionClient client, string key) =>
        Store
            .Setup(x => x.ForgetEndedSessionAsync(client, key, It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Once);

    private void SetupAcquire(string frontend, LeaseGrant? grant) =>
        Leases
            .Setup(x =>
                x.TryAcquireAsync(
                    LeaseKey(frontend),
                    It.Is<LeaseTerms>(terms => IsLeaseTerms(terms)),
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                grant is null ? LeaseAcquireResult.Held : LeaseAcquireResult.Acquired(grant)
            )
            .Verifiable();

    private void SetupRelease(LeaseGrant grant) =>
        Leases
            .Setup(x => x.ReleaseAsync(grant, null, CancellationToken.None))
            .ReturnsAsync(true)
            .Verifiable();

    private void SetupReleaseFailure(LeaseGrant grant, CoordinationException failure) =>
        Leases
            .Setup(x => x.ReleaseAsync(grant, null, CancellationToken.None))
            .Returns(() => ValueTask.FromException<bool>(failure))
            .Verifiable();

    private static CoordinationException CreateUnavailable() =>
        new(CoordinationErrorCodes.Unavailable, false, "Unavailable.");

    private void SetupEnd(
        string key,
        BffSessionMetadata metadata,
        string reason,
        bool ended = true
    ) =>
        Manager
            .Setup(x => x.EndAsync(null, key, metadata, reason, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ended)
            .Verifiable();

    #region RetireAsync Tests

    [Fact]
    public async Task RetireAsync_CurrentClient_EndsNothing()
    {
        SetupFindClients(CurrentClient);
        var retirement = CreateRetirement();

        Assert.True(await retirement.RetireAsync(CreateSet(), CancellationToken.None));
    }

    [Fact]
    public async Task RetireAsync_Always_AsksTheStoreToLeaveOutTheClientsOfTheFrontends()
    {
        Store
            .Setup(x =>
                x.FindClientsAsync(
                    It.Is<IReadOnlyCollection<BffSessionClient>>(except =>
                        except.SequenceEqual(new[] { CurrentClient })
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([])
            .Verifiable(Times.Once);
        var retirement = CreateRetirement();

        Assert.True(await retirement.RetireAsync(CreateSet(), CancellationToken.None));
    }

    [Fact]
    public async Task RetireAsync_RemovedFrontend_EndsItsSessionsAsFrontendRemoved()
    {
        var client = CurrentClient with { Frontend = RemovedFrontend };
        var first = CreateMetadata(client);
        var second = CreateMetadata(client);
        var lease = CreateGrant(RemovedFrontend);
        SetupFindClients(client);
        SetupAcquire(RemovedFrontend, lease);
        SetupFindByClient(client, "key-1", "key-2");
        SetupGet("key-1", CreateRecord("key-1", first));
        SetupGet("key-2", CreateRecord("key-2", second));
        SetupEnd("key-1", first, BffSessionEndReasons.FrontendRemoved);
        SetupEnd("key-2", second, BffSessionEndReasons.FrontendRemoved);
        SetupRelease(lease);
        var retirement = CreateRetirement();

        Assert.True(await retirement.RetireAsync(CreateSet(), CancellationToken.None));
    }

    [Fact]
    public async Task RetireAsync_ChangedClientId_EndsItsSessionsAsClientChanged()
    {
        var metadata = CreateMetadata(CurrentClient);
        var lease = CreateGrant(BffTestFrontends.Name);
        SetupFindClients(CurrentClient);
        SetupAcquire(BffTestFrontends.Name, lease);
        SetupFindByClient(CurrentClient, "key-1");
        SetupGet("key-1", CreateRecord("key-1", metadata));
        SetupEnd("key-1", metadata, BffSessionEndReasons.ClientChanged);
        SetupRelease(lease);
        var retirement = CreateRetirement();

        Assert.True(
            await retirement.RetireAsync(
                CreateSet(options => options.ClientId = "another-client"),
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task RetireAsync_ChangedAuthority_EndsItsSessionsAsClientChanged()
    {
        var metadata = CreateMetadata(CurrentClient);
        var lease = CreateGrant(BffTestFrontends.Name);
        SetupFindClients(CurrentClient);
        SetupAcquire(BffTestFrontends.Name, lease);
        SetupFindByClient(CurrentClient, "key-1");
        SetupGet("key-1", CreateRecord("key-1", metadata));
        SetupEnd("key-1", metadata, BffSessionEndReasons.ClientChanged);
        SetupRelease(lease);
        var retirement = CreateRetirement();

        Assert.True(
            await retirement.RetireAsync(
                CreateSet(options => options.Authority = "https://other-op.example.com"),
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task RetireAsync_LeaseHeldElsewhere_EndsNothingAndReportsIncomplete()
    {
        var client = CurrentClient with { Frontend = RemovedFrontend };
        SetupFindClients(client);
        SetupAcquire(RemovedFrontend, null);
        var retirement = CreateRetirement();

        Assert.False(await retirement.RetireAsync(CreateSet(), CancellationToken.None));
    }

    [Fact]
    public async Task RetireAsync_LeaseUnavailable_ThrowsStoreUnavailable()
    {
        var client = CurrentClient with { Frontend = RemovedFrontend };
        var failure = new CoordinationException(
            CoordinationErrorCodes.Unavailable,
            false,
            "Unavailable."
        );
        SetupFindClients(client);
        Leases
            .Setup(x =>
                x.TryAcquireAsync(
                    LeaseKey(RemovedFrontend),
                    It.Is<LeaseTerms>(terms => IsLeaseTerms(terms)),
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(() => ValueTask.FromException<LeaseAcquireResult>(failure))
            .Verifiable();
        var retirement = CreateRetirement();

        var exception = await Assert.ThrowsAsync<BffStoreUnavailableException>(async () =>
            await retirement.RetireAsync(CreateSet(), CancellationToken.None)
        );

        Assert.Same(failure, exception.InnerException);
    }

    [Fact]
    public async Task RetireAsync_RecordAlreadyGone_ForgetsItsKeyAndEndsTheRest()
    {
        var client = CurrentClient with { Frontend = RemovedFrontend };
        var remaining = CreateMetadata(client);
        var lease = CreateGrant(RemovedFrontend);
        SetupFindClients(client);
        SetupAcquire(RemovedFrontend, lease);
        SetupFindByClient(client, "key-1", "key-2");
        SetupGet("key-1", null);
        SetupForget(client, "key-1");
        SetupGet("key-2", CreateRecord("key-2", remaining));
        SetupEnd("key-2", remaining, BffSessionEndReasons.FrontendRemoved);
        SetupRelease(lease);
        var retirement = CreateRetirement();

        Assert.True(await retirement.RetireAsync(CreateSet(), CancellationToken.None));

        Manager.Verify(
            x =>
                x.EndAsync(
                    null,
                    "key-1",
                    It.IsAny<BffSessionMetadata>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task RetireAsync_ReadableRecord_EndsItAndDoesNotForgetIt()
    {
        var client = CurrentClient with { Frontend = RemovedFrontend };
        var metadata = CreateMetadata(client);
        var lease = CreateGrant(RemovedFrontend);
        SetupFindClients(client);
        SetupAcquire(RemovedFrontend, lease);
        SetupFindByClient(client, "key-1");
        SetupGet("key-1", CreateRecord("key-1", metadata));
        SetupEnd("key-1", metadata, BffSessionEndReasons.FrontendRemoved);
        SetupRelease(lease);
        var retirement = CreateRetirement();

        Assert.True(await retirement.RetireAsync(CreateSet(), CancellationToken.None));

        Store.Verify(
            x =>
                x.ForgetEndedSessionAsync(
                    It.IsAny<BffSessionClient>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task RetireAsync_SessionEndedElsewhere_EndsTheRestAndReportsComplete()
    {
        var client = CurrentClient with { Frontend = RemovedFrontend };
        var first = CreateMetadata(client);
        var second = CreateMetadata(client);
        var lease = CreateGrant(RemovedFrontend);
        SetupFindClients(client);
        SetupAcquire(RemovedFrontend, lease);
        SetupFindByClient(client, "key-1", "key-2");
        SetupGet("key-1", CreateRecord("key-1", first));
        SetupGet("key-2", CreateRecord("key-2", second));
        SetupEnd("key-1", first, BffSessionEndReasons.FrontendRemoved, ended: false);
        SetupEnd("key-2", second, BffSessionEndReasons.FrontendRemoved);
        SetupRelease(lease);
        var retirement = CreateRetirement();

        Assert.True(await retirement.RetireAsync(CreateSet(), CancellationToken.None));
    }

    [Fact]
    public async Task RetireAsync_EndingASessionFails_EndsTheOthersAndReportsIncomplete()
    {
        var client = CurrentClient with { Frontend = RemovedFrontend };
        var first = CreateMetadata(client);
        var second = CreateMetadata(client);
        var lease = CreateGrant(RemovedFrontend);
        var logger = new FakeLogger<BffSessionRetirement>();
        SetupFindClients(client);
        SetupAcquire(RemovedFrontend, lease);
        SetupFindByClient(client, "key-1", "key-2");
        SetupGet("key-1", CreateRecord("key-1", first));
        SetupGet("key-2", CreateRecord("key-2", second));
        Manager
            .Setup(x =>
                x.EndAsync(
                    null,
                    "key-1",
                    first,
                    BffSessionEndReasons.FrontendRemoved,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(() =>
                ValueTask.FromException<bool>(new InvalidOperationException("The end failed."))
            )
            .Verifiable();
        SetupEnd("key-2", second, BffSessionEndReasons.FrontendRemoved);
        SetupRelease(lease);
        var retirement = CreateRetirement(logger);

        var complete = await retirement.RetireAsync(CreateSet(), CancellationToken.None);

        Assert.False(complete);
        Assert.Contains(
            logger.Collector.GetSnapshot(),
            record =>
                record.Id.Id == EventIds.FrontendSessionRetirementFailed
                && record.Exception is InvalidOperationException
        );
    }

    [Fact]
    public async Task RetireAsync_ReadingASessionFails_EndsTheOthersAndReportsIncomplete()
    {
        var client = CurrentClient with { Frontend = RemovedFrontend };
        var second = CreateMetadata(client);
        var lease = CreateGrant(RemovedFrontend);
        var logger = new FakeLogger<BffSessionRetirement>();
        SetupFindClients(client);
        SetupAcquire(RemovedFrontend, lease);
        SetupFindByClient(client, "key-1", "key-2");
        Store
            .Setup(x => x.GetAsync("key-1", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("The read failed."))
            .Verifiable();
        SetupGet("key-2", CreateRecord("key-2", second));
        SetupEnd("key-2", second, BffSessionEndReasons.FrontendRemoved);
        SetupRelease(lease);
        var retirement = CreateRetirement(logger);

        var complete = await retirement.RetireAsync(CreateSet(), CancellationToken.None);

        Assert.False(complete);
        Assert.Contains(
            logger.Collector.GetSnapshot(),
            record =>
                record.Id.Id == EventIds.FrontendSessionRetirementFailed
                && record.Exception is InvalidOperationException
        );
    }

    [Fact]
    public async Task RetireAsync_ForgettingASessionFails_EndsTheOthersAndReportsIncomplete()
    {
        var client = CurrentClient with { Frontend = RemovedFrontend };
        var second = CreateMetadata(client);
        var lease = CreateGrant(RemovedFrontend);
        var logger = new FakeLogger<BffSessionRetirement>();
        SetupFindClients(client);
        SetupAcquire(RemovedFrontend, lease);
        SetupFindByClient(client, "key-1", "key-2");
        SetupGet("key-1", null);
        Store
            .Setup(x => x.ForgetEndedSessionAsync(client, "key-1", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("The forget failed."))
            .Verifiable();
        SetupGet("key-2", CreateRecord("key-2", second));
        SetupEnd("key-2", second, BffSessionEndReasons.FrontendRemoved);
        SetupRelease(lease);
        var retirement = CreateRetirement(logger);

        var complete = await retirement.RetireAsync(CreateSet(), CancellationToken.None);

        Assert.False(complete);
        Assert.Contains(
            logger.Collector.GetSnapshot(),
            record =>
                record.Id.Id == EventIds.FrontendSessionRetirementFailed
                && record.Exception is InvalidOperationException
        );
    }

    [Fact]
    public async Task RetireAsync_ReadingASessionIsUnavailable_Throws()
    {
        var client = CurrentClient with { Frontend = RemovedFrontend };
        var lease = CreateGrant(RemovedFrontend);
        SetupFindClients(client);
        SetupAcquire(RemovedFrontend, lease);
        SetupFindByClient(client, "key-1", "key-2");
        Store
            .Setup(x => x.GetAsync("key-1", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new BffStoreUnavailableException("The store is unavailable."))
            .Verifiable();
        SetupRelease(lease);
        var retirement = CreateRetirement();

        await Assert.ThrowsAsync<BffStoreUnavailableException>(async () =>
            await retirement.RetireAsync(CreateSet(), CancellationToken.None)
        );
    }

    [Fact]
    public async Task RetireAsync_Always_ReleasesTheLease()
    {
        var client = CurrentClient with { Frontend = RemovedFrontend };
        var lease = CreateGrant(RemovedFrontend);
        SetupFindClients(client);
        SetupAcquire(RemovedFrontend, lease);
        Store
            .Setup(x => x.FindByClientAsync(client, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new BffStoreUnavailableException("The store is unavailable."))
            .Verifiable();
        SetupRelease(lease);
        var retirement = CreateRetirement();

        await Assert.ThrowsAsync<BffStoreUnavailableException>(async () =>
            await retirement.RetireAsync(CreateSet(), CancellationToken.None)
        );
    }

    [Fact]
    public async Task RetireAsync_ReleaseFails_KeepsTheResultAndRetiresTheNextFrontend()
    {
        const string nextFrontend = "removed-next";
        var client = CurrentClient with { Frontend = RemovedFrontend };
        var nextClient = CurrentClient with { Frontend = nextFrontend };
        var metadata = CreateMetadata(client);
        var nextMetadata = CreateMetadata(nextClient);
        var lease = CreateGrant(RemovedFrontend);
        var nextLease = CreateGrant(nextFrontend);
        SetupFindClients(client, nextClient);
        SetupAcquire(RemovedFrontend, lease);
        SetupFindByClient(client, "key-1");
        SetupGet("key-1", CreateRecord("key-1", metadata));
        SetupEnd("key-1", metadata, BffSessionEndReasons.FrontendRemoved);
        SetupReleaseFailure(lease, CreateUnavailable());
        SetupAcquire(nextFrontend, nextLease);
        SetupFindByClient(nextClient, "key-2");
        SetupGet("key-2", CreateRecord("key-2", nextMetadata));
        SetupEnd("key-2", nextMetadata, BffSessionEndReasons.FrontendRemoved);
        SetupRelease(nextLease);
        var retirement = CreateRetirement();

        Assert.True(await retirement.RetireAsync(CreateSet(), CancellationToken.None));
    }

    [Fact]
    public async Task RetireAsync_ReleaseFails_LogsTheFailure()
    {
        var client = CurrentClient with { Frontend = RemovedFrontend };
        var metadata = CreateMetadata(client);
        var lease = CreateGrant(RemovedFrontend);
        var failure = CreateUnavailable();
        var logger = new FakeLogger<BffSessionRetirement>();
        SetupFindClients(client);
        SetupAcquire(RemovedFrontend, lease);
        SetupFindByClient(client, "key-1");
        SetupGet("key-1", CreateRecord("key-1", metadata));
        SetupEnd("key-1", metadata, BffSessionEndReasons.FrontendRemoved);
        SetupReleaseFailure(lease, failure);
        var retirement = CreateRetirement(logger);

        await retirement.RetireAsync(CreateSet(), CancellationToken.None);

        Assert.Contains(
            logger.Collector.GetSnapshot(),
            record =>
                record.Id.Id == EventIds.RetirementLeaseReleaseFailed
                && ReferenceEquals(record.Exception, failure)
        );
    }

    [Fact]
    public async Task RetireAsync_WorkAndReleaseFail_ThrowsTheFailureOfTheWork()
    {
        var client = CurrentClient with { Frontend = RemovedFrontend };
        var lease = CreateGrant(RemovedFrontend);
        var failure = new BffStoreUnavailableException("The store is unavailable.");
        SetupFindClients(client);
        SetupAcquire(RemovedFrontend, lease);
        Store
            .Setup(x => x.FindByClientAsync(client, It.IsAny<CancellationToken>()))
            .ThrowsAsync(failure)
            .Verifiable();
        SetupReleaseFailure(lease, CreateUnavailable());
        var retirement = CreateRetirement();

        var exception = await Assert.ThrowsAsync<BffStoreUnavailableException>(async () =>
            await retirement.RetireAsync(CreateSet(), CancellationToken.None)
        );

        Assert.Same(failure, exception);
    }

    #endregion
}
