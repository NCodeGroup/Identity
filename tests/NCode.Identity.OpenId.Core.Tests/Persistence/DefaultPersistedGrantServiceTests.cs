// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Moq;
using NCode.Buffers;
using NCode.Identity.Cryptography;
using NCode.Identity.Dispatch;
using NCode.Identity.OpenId.Authentication.Persistence;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Environments;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.Persistence.Stores;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Persistence;

public class DefaultPersistedGrantServiceTests : BaseTests
{
    private const string TenantId = "tenant-1";
    private const string GrantType = "authorization_code";
    private const string GrantKey = "grant-key";

    // The Base64 SHA-256 hash of the UTF-8 bytes of "tenant-1~~grant-key".
    private const string HashedKey = "iJKFPlZXtr6l3M7NoTbK8YaOyOulm9FHsI7A1E4wolc=";

    public DefaultPersistedGrantServiceTests()
    {
        MockCryptoService = CreateStrictMock<ICryptoService>();
        MockStoreManagerFactory = CreateStrictMock<IStoreManagerFactory>();
        MockStoreManager = CreateStrictMock<IStoreManager>();
        MockGrantStore = CreateStrictMock<IGrantStore>();
        MockPayloadProtector = CreateStrictMock<IGrantPayloadProtector>();
        MockJobDispatcher = CreateStrictMock<IJobDispatcher>();
        MockEnvironment = CreateStrictMock<OpenIdEnvironment>();

        MockContext = CreateStrictMock<OpenIdContext>();
        OpenIdContext = MockContext.Object;

        Service = new DefaultPersistedGrantService(
            TimeProvider.System,
            MockCryptoService.Object,
            MockStoreManagerFactory.Object,
            MockPayloadProtector.Object,
            MockJobDispatcher.Object
        );
    }

    private Mock<ICryptoService> MockCryptoService { get; }
    private Mock<IStoreManagerFactory> MockStoreManagerFactory { get; }
    private Mock<IStoreManager> MockStoreManager { get; }
    private Mock<IGrantStore> MockGrantStore { get; }
    private Mock<IGrantPayloadProtector> MockPayloadProtector { get; }
    private Mock<IJobDispatcher> MockJobDispatcher { get; }
    private List<IDispatchJob> EnlistedJobs { get; } = [];
    private List<IDispatchJob> CommittedJobs { get; } = [];
    private Mock<OpenIdEnvironment> MockEnvironment { get; }
    private Mock<OpenIdContext> MockContext { get; }
    private OpenIdContext OpenIdContext { get; }
    private JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web);
    private DefaultPersistedGrantService Service { get; }

    #region Scaffolding

    private PersistedGrantId CreateGrantId() =>
        Service.CreateGrantId(TenantId, GrantType, GrantKey);

    private static PersistedGrant CreateEnvelope(
        DateTimeOffset? consumedWhen = null,
        DateTimeOffset? revokedWhen = null,
        string? sessionId = null
    ) =>
        new()
        {
            GrantType = GrantType,
            HashedKey = HashedKey,
            GrantId = "grant-1",
            TenantId = TenantId,
            ClientId = "client-1",
            SubjectId = "subject-1",
            SessionId = sessionId,
            RefreshTokenLineageId = null,
            CreatedWhen = DateTimeOffset.UtcNow,
            ExpiresWhen = DateTimeOffset.UtcNow.AddHours(1),
            RevokedWhen = revokedWhen,
            ConsumedWhen = consumedWhen,
            ProtectedPayload = "protected",
        };

    private static PersistedGrant<string> CreateSuccessor() =>
        new()
        {
            Status = PersistedGrantStatus.Active,
            TenantId = TenantId,
            ClientId = "client-1",
            SubjectId = "subject-1",
            SessionId = null,
            RefreshTokenLineageId = "lineage-1",
            Payload = "successor",
        };

    private void SetupEnvironment() =>
        MockContext.SetupGet(x => x.Environment).Returns(MockEnvironment.Object).Verifiable();

    private void SetupStoreManager()
    {
        MockStoreManagerFactory
            .Setup(x => x.CreateAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(MockStoreManager.Object)
            .Verifiable();

        MockStoreManager
            .Setup(x => x.GetStore<IGrantStore>())
            .Returns(MockGrantStore.Object)
            .Verifiable();
        MockStoreManager.Setup(x => x.DisposeAsync()).Returns(ValueTask.CompletedTask).Verifiable();
    }

    private void SetupLookup(PersistedGrant envelope)
    {
        SetupStoreManager();

        MockGrantStore
            .Setup(x => x.GetOrDefaultAsync(GrantType, HashedKey, It.IsAny<CancellationToken>()))
            .ReturnsAsync(envelope)
            .Verifiable();
    }

    private void SetupLookupSequence(params PersistedGrant[] envelopes)
    {
        SetupStoreManager();

        var sequence = MockGrantStore.SetupSequence(x =>
            x.GetOrDefaultAsync(GrantType, HashedKey, It.IsAny<CancellationToken>())
        );
        foreach (var envelope in envelopes)
        {
            sequence = sequence.ReturnsAsync(envelope);
        }
    }

    private void SetupDeserialize()
    {
        SetupEnvironment();

        MockEnvironment.SetupGet(x => x.JsonSerializerOptions).Returns(JsonOptions).Verifiable();

        MockPayloadProtector
            .Setup(x =>
                x.UnprotectOrDefaultAsync<string>(
                    TenantId,
                    GrantType,
                    HashedKey,
                    It.IsAny<string>(),
                    JsonOptions,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new GrantPayload<string>("payload"))
            .Verifiable();
    }

    private void SetupSerialize()
    {
        SetupEnvironment();

        MockEnvironment.SetupGet(x => x.JsonSerializerOptions).Returns(JsonOptions).Verifiable();

        MockPayloadProtector
            .Setup(x =>
                x.ProtectAsync(
                    TenantId,
                    It.IsAny<string>(),
                    "successor",
                    JsonOptions,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync("protected-successor")
            .Verifiable();
    }

    private void SetupSerializeUpdatedPayload()
    {
        SetupEnvironment();

        MockEnvironment.SetupGet(x => x.JsonSerializerOptions).Returns(JsonOptions).Verifiable();

        MockPayloadProtector
            .Setup(x =>
                x.ProtectAsync(
                    TenantId,
                    HashedKey,
                    "payload",
                    JsonOptions,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync("protected-updated")
            .Verifiable();
    }

    private void SetupUnreadable()
    {
        SetupEnvironment();

        MockEnvironment.SetupGet(x => x.JsonSerializerOptions).Returns(JsonOptions).Verifiable();

        MockPayloadProtector
            .Setup(x =>
                x.UnprotectOrDefaultAsync<string>(
                    TenantId,
                    GrantType,
                    HashedKey,
                    It.IsAny<string>(),
                    JsonOptions,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync((GrantPayload<string>?)null)
            .Verifiable();
    }

    private void SetupUpdate(PersistedGrant envelope, ValueTask result) =>
        MockGrantStore
            .Setup(x => x.UpdateAsync(envelope, It.IsAny<CancellationToken>()))
            .Returns(result)
            .Verifiable();

    private void SetupSaveChanges(ValueTask result) =>
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(result)
            .Verifiable();

    private void SetupRevokeSessionGrants(
        string sessionId,
        DateTimeOffset revokedWhen,
        Times times
    ) =>
        MockGrantStore
            .Setup(x =>
                x.RevokeWhereAsync(
                    It.Is<GrantFilter>(filter =>
                        filter.SessionId == sessionId
                        && filter.SubjectId == null
                        && filter.ClientId == null
                        && filter.GrantId == null
                        && filter.GrantType == null
                    ),
                    revokedWhen,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(2L)
            .Verifiable(times);

    private sealed record TestJob(string Name) : IDispatchJob;

    // The jobs dispatched in the unit of work are held until a save commits them.
    private void SetupEnlistment() =>
        MockJobDispatcher
            .Setup(x =>
                x.DispatchAsync(
                    MockStoreManager.Object,
                    It.IsAny<IDispatchJob>(),
                    It.IsAny<DispatchOptions?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<IStoreManager, IDispatchJob, DispatchOptions?, CancellationToken>(
                (_, job, _, _) => EnlistedJobs.Add(job)
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

    // A save that fails drops the jobs enlisted since the last save, and one that succeeds commits them.
    private void SetupTransactionalSave(params Exception[] failures)
    {
        var calls = 0;
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                var call = calls++;
                var enlisted = EnlistedJobs.ToArray();
                EnlistedJobs.Clear();

                if (call < failures.Length)
                    return ValueTask.FromException(failures[call]);

                CommittedJobs.AddRange(enlisted);
                return ValueTask.CompletedTask;
            })
            .Verifiable();
    }

    #endregion

    #region CreateGrantId Tests

    [Fact]
    public void CreateGrantId_WhenTheKeyIsText_CarriesTheHashOfTheTenantAndTheKey()
    {
        var grantId = Service.CreateGrantId(TenantId, GrantType, GrantKey);

        Assert.Equal(TenantId, grantId.TenantId);
        Assert.Equal(GrantType, grantId.GrantType);
        Assert.Equal(HashedKey, grantId.HashedKey);
    }

    [Fact]
    public void CreateGrantId_WhenTheKeyIsASecret_CarriesTheSameHashAsItsText()
    {
        using var grantKey = Secret.Create<char>(GrantKey);

        var grantId = Service.CreateGrantId(TenantId, GrantType, grantKey);

        Assert.Equal(TenantId, grantId.TenantId);
        Assert.Equal(GrantType, grantId.GrantType);
        Assert.Equal(HashedKey, grantId.HashedKey);
    }

    [Fact]
    public void CreateGrantId_WhenTheTenantDiffers_CarriesAnotherHash()
    {
        var grantId = Service.CreateGrantId("tenant-2", GrantType, GrantKey);

        Assert.NotEqual(HashedKey, grantId.HashedKey);
    }

    #endregion

    #region GetOrDefaultAsync Tests

    [Fact]
    public async Task GetOrDefaultAsync_WhenThePayloadIsUnreadable_ReturnsNull()
    {
        var envelope = CreateEnvelope();
        SetupLookup(envelope);
        SetupUnreadable();

        var result = await Service.GetOrDefaultAsync<string>(
            OpenIdContext,
            CreateGrantId(),
            CancellationToken.None
        );

        Assert.Null(result);
    }

    #endregion

    #region ConsumeOnceOrDefault Tests

    [Fact]
    public async Task ConsumeOnceOrDefault_WhenTheGrantIsActive_ConsumesAndReturnsIt()
    {
        var envelope = CreateEnvelope();
        SetupLookup(envelope);
        SetupDeserialize();
        SetupUpdate(envelope, ValueTask.CompletedTask);
        SetupSaveChanges(ValueTask.CompletedTask);

        var result = await Service.ConsumeOnceOrDefault<string>(
            OpenIdContext,
            CreateGrantId(),
            CancellationToken.None
        );

        Assert.NotNull(result);
        Assert.Equal(PersistedGrantStatus.Active, result.Value.Status);
        Assert.Equal("payload", result.Value.Payload);
        Assert.NotNull(result.Value.ConsumedWhen);
        Assert.Equal(envelope.ConsumedWhen, result.Value.ConsumedWhen);
    }

    [Fact]
    public async Task ConsumeOnceOrDefault_WhenAnotherRequestSavesFirst_ReturnsNull()
    {
        var envelope = CreateEnvelope();
        SetupLookup(envelope);
        SetupDeserialize();
        SetupUpdate(envelope, ValueTask.CompletedTask);
        SetupSaveChanges(ValueTask.FromException(new StoreConcurrencyException("conflict")));

        var result = await Service.ConsumeOnceOrDefault<string>(
            OpenIdContext,
            CreateGrantId(),
            CancellationToken.None
        );

        Assert.Null(result);
    }

    [Fact]
    public async Task ConsumeOnceOrDefault_WhenTheStoreSeesAStaleToken_ReturnsNull()
    {
        var envelope = CreateEnvelope();
        SetupLookup(envelope);
        SetupDeserialize();
        SetupUpdate(envelope, ValueTask.FromException(new StoreConcurrencyException("conflict")));

        var result = await Service.ConsumeOnceOrDefault<string>(
            OpenIdContext,
            CreateGrantId(),
            CancellationToken.None
        );

        Assert.Null(result);
    }

    [Fact]
    public async Task ConsumeOnceOrDefault_WhenAlreadyConsumed_ReturnsNull()
    {
        var envelope = CreateEnvelope(consumedWhen: DateTimeOffset.UtcNow.AddMinutes(-1));
        SetupLookup(envelope);
        SetupEnvironment();

        var result = await Service.ConsumeOnceOrDefault<string>(
            OpenIdContext,
            CreateGrantId(),
            CancellationToken.None
        );

        Assert.Null(result);
    }

    [Fact]
    public async Task ConsumeOnceOrDefault_WhenThePayloadIsUnreadable_ReturnsNullWithoutConsuming()
    {
        var envelope = CreateEnvelope();
        SetupLookup(envelope);
        SetupUnreadable();

        var result = await Service.ConsumeOnceOrDefault<string>(
            OpenIdContext,
            CreateGrantId(),
            CancellationToken.None
        );

        Assert.Null(result);
        Assert.Null(envelope.ConsumedWhen);
    }

    #endregion

    #region SetRevokedOnceAsync Tests

    [Fact]
    public async Task SetRevokedOnceAsync_WhenTheFirstSaveLosesARace_ReadsTheGrantAgainAndRevokesIt()
    {
        var first = CreateEnvelope();
        var second = CreateEnvelope();
        var revokedWhen = DateTimeOffset.UtcNow;
        SetupLookupSequence(first, second);
        MockGrantStore
            .Setup(x => x.UpdateAsync(It.IsAny<PersistedGrant>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Exactly(2));
        MockStoreManager.SetupSaveChangesFailingOnce(
            new StoreConcurrencyException("conflict"),
            Times.Exactly(2)
        );

        var result = await Service.SetRevokedOnceAsync(
            OpenIdContext,
            CreateGrantId(),
            revokedWhen,
            CancellationToken.None
        );

        Assert.True(result);
        Assert.Equal(revokedWhen, second.RevokedWhen);
    }

    [Fact]
    public async Task SetRevokedOnceAsync_WhenAConcurrentRequestRevokedItFirst_ReturnsFalse()
    {
        var first = CreateEnvelope();
        var second = CreateEnvelope(revokedWhen: DateTimeOffset.UtcNow.AddMinutes(-1));
        SetupLookupSequence(first, second);
        MockGrantStore
            .Setup(x => x.UpdateAsync(It.IsAny<PersistedGrant>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Once());
        SetupSaveChanges(ValueTask.FromException(new StoreConcurrencyException("conflict")));

        var result = await Service.SetRevokedOnceAsync(
            OpenIdContext,
            CreateGrantId(),
            DateTimeOffset.UtcNow,
            CancellationToken.None
        );

        Assert.False(result);
    }

    [Fact]
    public async Task SetRevokedOnceAsync_WhenTheGrantExpired_RevokesItAndReturnsTrue()
    {
        var envelope = CreateEnvelope();
        envelope.ExpiresWhen = DateTimeOffset.UtcNow.AddHours(-1);
        var revokedWhen = DateTimeOffset.UtcNow;
        SetupLookup(envelope);
        SetupUpdate(envelope, ValueTask.CompletedTask);
        SetupSaveChanges(ValueTask.CompletedTask);

        var result = await Service.SetRevokedOnceAsync(
            OpenIdContext,
            CreateGrantId(),
            revokedWhen,
            CancellationToken.None
        );

        Assert.True(result);
        Assert.Equal(revokedWhen, envelope.RevokedWhen);
    }

    [Fact]
    public async Task SetRevokedOnceAsync_WhenTheGrantIsUnknown_ReturnsFalse()
    {
        SetupStoreManager();
        MockGrantStore
            .Setup(x => x.GetOrDefaultAsync(GrantType, HashedKey, It.IsAny<CancellationToken>()))
            .ReturnsAsync((PersistedGrant?)null)
            .Verifiable();

        var result = await Service.SetRevokedOnceAsync(
            OpenIdContext,
            CreateGrantId(),
            DateTimeOffset.UtcNow,
            CancellationToken.None
        );

        Assert.False(result);
    }

    [Fact]
    public async Task SetRevokedOnceAsync_WhenEverySaveLosesARace_Throws()
    {
        SetupLookupSequence(CreateEnvelope(), CreateEnvelope(), CreateEnvelope());
        MockGrantStore
            .Setup(x => x.UpdateAsync(It.IsAny<PersistedGrant>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Exactly(3));
        SetupSaveChanges(ValueTask.FromException(new StoreConcurrencyException("conflict")));

        await Assert.ThrowsAsync<StoreConcurrencyException>(async () =>
            await Service.SetRevokedOnceAsync(
                OpenIdContext,
                CreateGrantId(),
                DateTimeOffset.UtcNow,
                CancellationToken.None
            )
        );
    }

    #endregion

    #region RevokeSessionOnceAsync Tests

    [Fact]
    public async Task RevokeSessionOnceAsync_WhenTheSessionIsActive_RevokesItAndItsGrantsInOneSave()
    {
        var envelope = CreateEnvelope(sessionId: "sid-1");
        var revokedWhen = DateTimeOffset.UtcNow;
        SetupLookup(envelope);
        SetupUpdate(envelope, ValueTask.CompletedTask);
        SetupRevokeSessionGrants("sid-1", revokedWhen, Times.Once());
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Once());
        SetupDeserialize();

        var result = await Service.RevokeSessionOnceAsync<string>(
            OpenIdContext,
            CreateGrantId(),
            revokedWhen,
            CancellationToken.None
        );

        Assert.Equal(PersistedGrantStatus.Revoked, result?.Status);
        Assert.Equal("payload", result?.Payload);
        Assert.Equal(revokedWhen, envelope.RevokedWhen);
    }

    [Fact]
    public async Task RevokeSessionOnceAsync_WhenThePayloadIsUnreadable_RevokesTheSessionAndReturnsNull()
    {
        var envelope = CreateEnvelope(sessionId: "sid-1");
        var revokedWhen = DateTimeOffset.UtcNow;
        SetupLookup(envelope);
        SetupUpdate(envelope, ValueTask.CompletedTask);
        SetupRevokeSessionGrants("sid-1", revokedWhen, Times.Once());
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Once());
        SetupUnreadable();

        var result = await Service.RevokeSessionOnceAsync<string>(
            OpenIdContext,
            CreateGrantId(),
            revokedWhen,
            CancellationToken.None
        );

        Assert.Null(result);
        Assert.Equal(revokedWhen, envelope.RevokedWhen);
    }

    [Fact]
    public async Task RevokeSessionOnceAsync_WhenTheGrantCarriesNoSessionId_RevokesOnlyTheGrant()
    {
        var envelope = CreateEnvelope();
        var revokedWhen = DateTimeOffset.UtcNow;
        SetupLookup(envelope);
        SetupUpdate(envelope, ValueTask.CompletedTask);
        SetupSaveChanges(ValueTask.CompletedTask);
        SetupDeserialize();

        var result = await Service.RevokeSessionOnceAsync<string>(
            OpenIdContext,
            CreateGrantId(),
            revokedWhen,
            CancellationToken.None
        );

        Assert.Equal(PersistedGrantStatus.Revoked, result?.Status);
        Assert.Equal("payload", result?.Payload);
        Assert.Equal(revokedWhen, envelope.RevokedWhen);
    }

    [Fact]
    public async Task RevokeSessionOnceAsync_WhenAlreadyRevoked_ReturnsNullWithoutSaving()
    {
        var revokedWhen = DateTimeOffset.UtcNow.AddMinutes(-1);
        var envelope = CreateEnvelope(revokedWhen: revokedWhen, sessionId: "sid-1");
        SetupLookup(envelope);

        var result = await Service.RevokeSessionOnceAsync<string>(
            OpenIdContext,
            CreateGrantId(),
            DateTimeOffset.UtcNow,
            CancellationToken.None
        );

        Assert.Null(result);
        Assert.Equal(revokedWhen, envelope.RevokedWhen);
    }

    [Fact]
    public async Task RevokeSessionOnceAsync_WhenTheGrantIsUnknown_ReturnsNull()
    {
        SetupStoreManager();
        MockGrantStore
            .Setup(x => x.GetOrDefaultAsync(GrantType, HashedKey, It.IsAny<CancellationToken>()))
            .ReturnsAsync((PersistedGrant?)null)
            .Verifiable();

        var result = await Service.RevokeSessionOnceAsync<string>(
            OpenIdContext,
            CreateGrantId(),
            DateTimeOffset.UtcNow,
            CancellationToken.None
        );

        Assert.Null(result);
    }

    [Fact]
    public async Task RevokeSessionOnceAsync_WhenTheGrantBelongsToAnotherTenant_ReturnsNull()
    {
        var envelope = CreateEnvelope(sessionId: "sid-1");
        SetupLookup(envelope);

        var result = await Service.RevokeSessionOnceAsync<string>(
            OpenIdContext,
            CreateGrantId() with
            {
                TenantId = "tenant-2",
            },
            DateTimeOffset.UtcNow,
            CancellationToken.None
        );

        Assert.Null(result);
        Assert.Null(envelope.RevokedWhen);
    }

    [Fact]
    public async Task RevokeSessionOnceAsync_WhenTheFirstSaveLosesARace_ReadsTheGrantsAgainAndRevokesThem()
    {
        var first = CreateEnvelope(sessionId: "sid-1");
        var second = CreateEnvelope(sessionId: "sid-1");
        var revokedWhen = DateTimeOffset.UtcNow;
        SetupLookupSequence(first, second);
        MockGrantStore
            .Setup(x => x.UpdateAsync(It.IsAny<PersistedGrant>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Exactly(2));
        SetupRevokeSessionGrants("sid-1", revokedWhen, Times.Exactly(2));
        MockStoreManager.SetupSaveChangesFailingOnce(
            new StoreConcurrencyException("conflict"),
            Times.Exactly(2)
        );
        SetupDeserialize();

        var result = await Service.RevokeSessionOnceAsync<string>(
            OpenIdContext,
            CreateGrantId(),
            revokedWhen,
            CancellationToken.None
        );

        Assert.Equal(PersistedGrantStatus.Revoked, result?.Status);
        Assert.Equal("payload", result?.Payload);
        Assert.Equal(revokedWhen, second.RevokedWhen);
    }

    [Fact]
    public async Task RevokeSessionOnceAsync_WhenTheFirstSaveLosesARace_ReturnsTheSessionAsTheCommittingAttemptReadIt()
    {
        var first = CreateEnvelope(sessionId: "sid-1");
        var second = CreateEnvelope(sessionId: "sid-1");
        second.ProtectedPayload = "protected-second";
        var revokedWhen = DateTimeOffset.UtcNow;
        SetupLookupSequence(first, second);
        MockGrantStore
            .Setup(x => x.UpdateAsync(It.IsAny<PersistedGrant>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Exactly(2));
        SetupRevokeSessionGrants("sid-1", revokedWhen, Times.Exactly(2));
        MockStoreManager.SetupSaveChangesFailingOnce(
            new StoreConcurrencyException("conflict"),
            Times.Exactly(2)
        );
        SetupEnvironment();
        MockEnvironment.SetupGet(x => x.JsonSerializerOptions).Returns(JsonOptions).Verifiable();
        MockPayloadProtector
            .Setup(x =>
                x.UnprotectOrDefaultAsync<string>(
                    TenantId,
                    GrantType,
                    HashedKey,
                    "protected",
                    JsonOptions,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new GrantPayload<string>("first"))
            .Verifiable();
        MockPayloadProtector
            .Setup(x =>
                x.UnprotectOrDefaultAsync<string>(
                    TenantId,
                    GrantType,
                    HashedKey,
                    "protected-second",
                    JsonOptions,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new GrantPayload<string>("second"))
            .Verifiable();

        var result = await Service.RevokeSessionOnceAsync<string>(
            OpenIdContext,
            CreateGrantId(),
            revokedWhen,
            CancellationToken.None
        );

        Assert.Equal("second", result?.Payload);
    }

    [Fact]
    public async Task RevokeSessionOnceAsync_WhenEverySaveLosesARace_Throws()
    {
        var revokedWhen = DateTimeOffset.UtcNow;
        SetupLookupSequence(
            CreateEnvelope(sessionId: "sid-1"),
            CreateEnvelope(sessionId: "sid-1"),
            CreateEnvelope(sessionId: "sid-1")
        );
        MockGrantStore
            .Setup(x => x.UpdateAsync(It.IsAny<PersistedGrant>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Exactly(3));
        SetupRevokeSessionGrants("sid-1", revokedWhen, Times.Exactly(3));
        SetupSaveChanges(ValueTask.FromException(new StoreConcurrencyException("conflict")));
        SetupDeserialize();

        await Assert.ThrowsAsync<StoreConcurrencyException>(async () =>
            await Service.RevokeSessionOnceAsync<string>(
                OpenIdContext,
                CreateGrantId(),
                revokedWhen,
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task RevokeSessionOnceAsync_WhenTheRevocationCommits_WritesItsJobsOnce()
    {
        var envelope = CreateEnvelope(sessionId: "sid-1");
        var revokedWhen = DateTimeOffset.UtcNow;
        SetupLookup(envelope);
        SetupUpdate(envelope, ValueTask.CompletedTask);
        SetupRevokeSessionGrants("sid-1", revokedWhen, Times.Once());
        SetupEnlistment();
        SetupTransactionalSave();
        SetupDeserialize();

        var result = await Service.RevokeSessionOnceAsync<string>(
            OpenIdContext,
            CreateGrantId(),
            revokedWhen,
            (claimed, _) =>
            {
                IReadOnlyList<IDispatchJob> jobs = [new TestJob(claimed.Payload)];
                return ValueTask.FromResult(jobs);
            },
            CancellationToken.None
        );

        Assert.Equal("payload", result?.Payload);
        var committed = Assert.Single(CommittedJobs);
        Assert.Equal(new TestJob("payload"), committed);
    }

    [Fact]
    public async Task RevokeSessionOnceAsync_CreatesTheJobsBeforeItStagesTheRevocation()
    {
        var envelope = CreateEnvelope(sessionId: "sid-1");
        var revokedWhen = DateTimeOffset.UtcNow;
        var isStaged = false;
        SetupLookup(envelope);
        MockGrantStore
            .Setup(x => x.UpdateAsync(envelope, It.IsAny<CancellationToken>()))
            .Callback(() => isStaged = true)
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        SetupRevokeSessionGrants("sid-1", revokedWhen, Times.Once());
        SetupEnlistment();
        SetupTransactionalSave();
        SetupDeserialize();

        var wasStagedWhenCreated = true;
        await Service.RevokeSessionOnceAsync<string>(
            OpenIdContext,
            CreateGrantId(),
            revokedWhen,
            (claimed, _) =>
            {
                wasStagedWhenCreated = isStaged;
                IReadOnlyList<IDispatchJob> jobs = [new TestJob(claimed.Payload)];
                return ValueTask.FromResult(jobs);
            },
            CancellationToken.None
        );

        Assert.False(wasStagedWhenCreated);
        Assert.Single(CommittedJobs);
    }

    [Fact]
    public async Task RevokeSessionOnceAsync_WhenTheRevocationRollsBack_WritesNoJob()
    {
        var envelope = CreateEnvelope(sessionId: "sid-1");
        var revokedWhen = DateTimeOffset.UtcNow;
        SetupLookup(envelope);
        SetupUpdate(envelope, ValueTask.CompletedTask);
        SetupRevokeSessionGrants("sid-1", revokedWhen, Times.Once());
        SetupEnlistment();
        SetupTransactionalSave(new InvalidOperationException("boom"));
        SetupDeserialize();

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Service.RevokeSessionOnceAsync<string>(
                OpenIdContext,
                CreateGrantId(),
                revokedWhen,
                (_, _) =>
                {
                    IReadOnlyList<IDispatchJob> jobs = [new TestJob("job")];
                    return ValueTask.FromResult(jobs);
                },
                CancellationToken.None
            )
        );

        Assert.Empty(CommittedJobs);
    }

    [Fact]
    public async Task RevokeSessionOnceAsync_WhenTheFirstSaveLosesARace_WritesTheJobsOfTheCommittingAttemptOnly()
    {
        var first = CreateEnvelope(sessionId: "sid-1");
        var second = CreateEnvelope(sessionId: "sid-1");
        var revokedWhen = DateTimeOffset.UtcNow;
        var attempts = 0;
        SetupLookupSequence(first, second);
        MockGrantStore
            .Setup(x => x.UpdateAsync(It.IsAny<PersistedGrant>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Exactly(2));
        SetupRevokeSessionGrants("sid-1", revokedWhen, Times.Exactly(2));
        SetupEnlistment();
        SetupTransactionalSave(new StoreConcurrencyException("conflict"));
        SetupDeserialize();

        await Service.RevokeSessionOnceAsync<string>(
            OpenIdContext,
            CreateGrantId(),
            revokedWhen,
            (_, _) =>
            {
                attempts++;
                IReadOnlyList<IDispatchJob> jobs = [new TestJob($"attempt-{attempts}")];
                return ValueTask.FromResult(jobs);
            },
            CancellationToken.None
        );

        var committed = Assert.Single(CommittedJobs);
        Assert.Equal(new TestJob("attempt-2"), committed);
    }

    [Fact]
    public async Task RevokeSessionOnceAsync_WhenThePayloadIsUnreadable_RevokesTheSessionWithoutCreatingJobs()
    {
        var envelope = CreateEnvelope(sessionId: "sid-1");
        var revokedWhen = DateTimeOffset.UtcNow;
        SetupLookup(envelope);
        SetupUpdate(envelope, ValueTask.CompletedTask);
        SetupRevokeSessionGrants("sid-1", revokedWhen, Times.Once());
        SetupTransactionalSave();
        SetupUnreadable();

        var result = await Service.RevokeSessionOnceAsync<string>(
            OpenIdContext,
            CreateGrantId(),
            revokedWhen,
            (_, _) => throw new InvalidOperationException("The factory must not be called."),
            CancellationToken.None
        );

        Assert.Null(result);
        Assert.Equal(revokedWhen, envelope.RevokedWhen);
        Assert.Empty(CommittedJobs);
    }

    #endregion

    #region TryRevokeOnceAsync Tests

    [Fact]
    public async Task TryRevokeOnceAsync_WhenTheGrantIsActive_RevokesItAndReturnsTrue()
    {
        var envelope = CreateEnvelope();
        var revokedWhen = DateTimeOffset.UtcNow;
        SetupLookup(envelope);
        SetupUpdate(envelope, ValueTask.CompletedTask);
        SetupSaveChanges(ValueTask.CompletedTask);

        var result = await Service.TryRevokeOnceAsync(
            OpenIdContext,
            CreateGrantId(),
            revokedWhen,
            CancellationToken.None
        );

        Assert.True(result);
        Assert.Equal(revokedWhen, envelope.RevokedWhen);
    }

    [Fact]
    public async Task TryRevokeOnceAsync_WhenAnotherRequestSpentTheGrantFirst_ReturnsFalse()
    {
        SetupLookupSequence(CreateEnvelope(), CreateEnvelope(revokedWhen: DateTimeOffset.UtcNow));
        MockGrantStore
            .Setup(x => x.UpdateAsync(It.IsAny<PersistedGrant>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Once());
        SetupSaveChanges(ValueTask.FromException(new StoreConcurrencyException("conflict")));

        var result = await Service.TryRevokeOnceAsync(
            OpenIdContext,
            CreateGrantId(),
            DateTimeOffset.UtcNow,
            CancellationToken.None
        );

        Assert.False(result);
    }

    [Fact]
    public async Task TryRevokeOnceAsync_WhenAConflictingWriteLeftTheGrantActive_ReadsItAgainAndRevokesIt()
    {
        var first = CreateEnvelope();
        var second = CreateEnvelope();
        var revokedWhen = DateTimeOffset.UtcNow;
        SetupLookupSequence(first, second);
        MockGrantStore
            .Setup(x => x.UpdateAsync(It.IsAny<PersistedGrant>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Exactly(2));
        MockStoreManager.SetupSaveChangesFailingOnce(
            new StoreConcurrencyException("conflict"),
            Times.Exactly(2)
        );

        var result = await Service.TryRevokeOnceAsync(
            OpenIdContext,
            CreateGrantId(),
            revokedWhen,
            CancellationToken.None
        );

        Assert.True(result);
        Assert.Equal(revokedWhen, second.RevokedWhen);
    }

    [Fact]
    public async Task TryRevokeOnceAsync_WhenTheGrantIsRevoked_ReturnsFalse()
    {
        var envelope = CreateEnvelope(revokedWhen: DateTimeOffset.UtcNow.AddMinutes(-1));
        SetupLookup(envelope);

        var result = await Service.TryRevokeOnceAsync(
            OpenIdContext,
            CreateGrantId(),
            DateTimeOffset.UtcNow,
            CancellationToken.None
        );

        Assert.False(result);
    }

    #endregion

    #region ReplaceOnceOrDefault Tests

    [Fact]
    public async Task ReplaceOnceOrDefault_WhenTheReplacedGrantIsActive_RevokesItAndStoresTheSuccessor()
    {
        var replaced = CreateEnvelope();
        var createdWhen = DateTimeOffset.UtcNow;
        SetupLookup(replaced);
        SetupSerialize();
        MockCryptoService
            .Setup(x => x.GenerateKey(16, BinaryTextFormat.Base64UrlStrict))
            .Returns("grant-2")
            .Verifiable();
        SetupUpdate(replaced, ValueTask.CompletedTask);
        MockGrantStore
            .Setup(x =>
                x.AddAsync(
                    It.Is<PersistedGrant>(g => g.GrantId == "grant-2" && g.RevokedWhen == null),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        SetupSaveChanges(ValueTask.CompletedTask);

        var result = await Service.ReplaceOnceOrDefault(
            OpenIdContext,
            CreateGrantId(),
            CreateGrantId(),
            CreateSuccessor(),
            createdWhen,
            TimeSpan.FromHours(1),
            CancellationToken.None
        );

        Assert.Equal("grant-2", result);
        Assert.Equal(createdWhen, replaced.RevokedWhen);
        Assert.Equal(createdWhen, replaced.ConsumedWhen);
    }

    [Fact]
    public async Task ReplaceOnceOrDefault_WhenAnotherRequestSpentTheGrantFirst_ReturnsNull()
    {
        SetupLookupSequence(CreateEnvelope(), CreateEnvelope(revokedWhen: DateTimeOffset.UtcNow));
        SetupSerialize();
        MockCryptoService
            .Setup(x => x.GenerateKey(16, BinaryTextFormat.Base64UrlStrict))
            .Returns("grant-2")
            .Verifiable();
        MockGrantStore
            .Setup(x => x.UpdateAsync(It.IsAny<PersistedGrant>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Once());
        MockGrantStore
            .Setup(x =>
                x.AddAsync(
                    It.Is<PersistedGrant>(g => g.GrantId == "grant-2" && g.RevokedWhen == null),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Once());
        SetupSaveChanges(ValueTask.FromException(new StoreConcurrencyException("conflict")));

        var result = await Service.ReplaceOnceOrDefault(
            OpenIdContext,
            CreateGrantId(),
            CreateGrantId(),
            CreateSuccessor(),
            DateTimeOffset.UtcNow,
            TimeSpan.FromHours(1),
            CancellationToken.None
        );

        Assert.Null(result);
    }

    [Fact]
    public async Task ReplaceOnceOrDefault_WhenAConflictingWriteLeftTheGrantActive_ReadsItAgainAndStoresTheSuccessor()
    {
        var first = CreateEnvelope();
        var second = CreateEnvelope();
        var createdWhen = DateTimeOffset.UtcNow;
        SetupLookupSequence(first, second);
        SetupSerialize();
        MockCryptoService
            .Setup(x => x.GenerateKey(16, BinaryTextFormat.Base64UrlStrict))
            .Returns("grant-2")
            .Verifiable();
        MockGrantStore
            .Setup(x => x.UpdateAsync(It.IsAny<PersistedGrant>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Exactly(2));
        MockGrantStore
            .Setup(x =>
                x.AddAsync(
                    It.Is<PersistedGrant>(g => g.GrantId == "grant-2" && g.RevokedWhen == null),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Exactly(2));
        MockStoreManager.SetupSaveChangesFailingOnce(
            new StoreConcurrencyException("conflict"),
            Times.Exactly(2)
        );

        var result = await Service.ReplaceOnceOrDefault(
            OpenIdContext,
            CreateGrantId(),
            CreateGrantId(),
            CreateSuccessor(),
            createdWhen,
            TimeSpan.FromHours(1),
            CancellationToken.None
        );

        Assert.Equal("grant-2", result);
        Assert.Equal(createdWhen, second.RevokedWhen);
        Assert.Equal(createdWhen, second.ConsumedWhen);
    }

    [Fact]
    public async Task ReplaceOnceOrDefault_WhenTheReplacedGrantIsRevoked_ReturnsNull()
    {
        var replaced = CreateEnvelope(revokedWhen: DateTimeOffset.UtcNow.AddMinutes(-1));
        SetupLookup(replaced);

        var result = await Service.ReplaceOnceOrDefault(
            OpenIdContext,
            CreateGrantId(),
            CreateGrantId(),
            CreateSuccessor(),
            DateTimeOffset.UtcNow,
            TimeSpan.FromHours(1),
            CancellationToken.None
        );

        Assert.Null(result);
    }

    #endregion

    #region AddToRefreshTokenLineageOrDefault Tests

    [Fact]
    public async Task AddToRefreshTokenLineageOrDefault_WhenAGrantOfTheLineageIsActive_UpdatesItAndStoresTheGrant()
    {
        var active = CreateEnvelope();
        SetupStoreManager();
        SetupSerialize();
        MockCryptoService
            .Setup(x => x.GenerateKey(16, BinaryTextFormat.Base64UrlStrict))
            .Returns("grant-2")
            .Verifiable();
        MockGrantStore
            .Setup(x =>
                x.GetActiveByRefreshTokenLineageAsync("lineage-1", It.IsAny<CancellationToken>())
            )
            .ReturnsAsync([active])
            .Verifiable();
        SetupUpdate(active, ValueTask.CompletedTask);
        MockGrantStore
            .Setup(x =>
                x.AddAsync(
                    It.Is<PersistedGrant>(g =>
                        g.GrantId == "grant-2"
                        && g.RefreshTokenLineageId == "lineage-1"
                        && g.RevokedWhen == null
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        SetupSaveChanges(ValueTask.CompletedTask);

        var result = await Service.AddToRefreshTokenLineageOrDefault(
            OpenIdContext,
            CreateGrantId(),
            CreateSuccessor(),
            DateTimeOffset.UtcNow,
            TimeSpan.FromHours(1),
            CancellationToken.None
        );

        Assert.Equal("grant-2", result);
    }

    [Fact]
    public async Task AddToRefreshTokenLineageOrDefault_WhenNoGrantOfTheLineageIsActive_ReturnsNull()
    {
        SetupStoreManager();
        MockGrantStore
            .Setup(x =>
                x.GetActiveByRefreshTokenLineageAsync("lineage-1", It.IsAny<CancellationToken>())
            )
            .ReturnsAsync([CreateEnvelope(revokedWhen: DateTimeOffset.UtcNow.AddMinutes(-1))])
            .Verifiable();

        var result = await Service.AddToRefreshTokenLineageOrDefault(
            OpenIdContext,
            CreateGrantId(),
            CreateSuccessor(),
            DateTimeOffset.UtcNow,
            TimeSpan.FromHours(1),
            CancellationToken.None
        );

        Assert.Null(result);
    }

    [Fact]
    public async Task AddToRefreshTokenLineageOrDefault_WhenTheSaveLosesARace_ReadsTheLineageAgain()
    {
        var active = CreateEnvelope();
        SetupStoreManager();
        SetupSerialize();
        MockCryptoService
            .Setup(x => x.GenerateKey(16, BinaryTextFormat.Base64UrlStrict))
            .Returns("grant-2")
            .Verifiable();
        MockGrantStore
            .SetupSequence(x =>
                x.GetActiveByRefreshTokenLineageAsync("lineage-1", It.IsAny<CancellationToken>())
            )
            .ReturnsAsync([active])
            .ReturnsAsync([]);
        SetupUpdate(active, ValueTask.CompletedTask);
        MockGrantStore
            .Setup(x => x.AddAsync(It.IsAny<PersistedGrant>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        SetupSaveChanges(ValueTask.FromException(new StoreConcurrencyException("conflict")));

        var result = await Service.AddToRefreshTokenLineageOrDefault(
            OpenIdContext,
            CreateGrantId(),
            CreateSuccessor(),
            DateTimeOffset.UtcNow,
            TimeSpan.FromHours(1),
            CancellationToken.None
        );

        Assert.Null(result);
    }

    [Fact]
    public async Task AddToRefreshTokenLineageOrDefault_WhenTheGrantNamesNoLineage_Throws()
    {
        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await Service.AddToRefreshTokenLineageOrDefault(
                OpenIdContext,
                CreateGrantId(),
                CreateSuccessor() with
                {
                    RefreshTokenLineageId = null,
                },
                DateTimeOffset.UtcNow,
                TimeSpan.FromHours(1),
                CancellationToken.None
            )
        );
    }

    #endregion

    #region RevokeByRefreshTokenLineageAsync Tests

    [Fact]
    public async Task RevokeByRefreshTokenLineageAsync_WhenTheFirstSaveLosesARace_ReadsTheLineageAgain()
    {
        SetupStoreManager();
        MockGrantStore
            .Setup(x =>
                x.RevokeByRefreshTokenLineageAsync(
                    "lineage-1",
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(2L)
            .Verifiable(Times.Exactly(2));
        MockStoreManager.SetupSaveChangesFailingOnce(
            new StoreConcurrencyException("conflict"),
            Times.Exactly(2)
        );

        var result = await Service.RevokeByRefreshTokenLineageAsync(
            OpenIdContext,
            "lineage-1",
            DateTimeOffset.UtcNow,
            CancellationToken.None
        );

        Assert.Equal(2L, result);
    }

    [Fact]
    public async Task RevokeByRefreshTokenLineageAsync_WhenEverySaveLosesARace_Throws()
    {
        SetupStoreManager();
        MockGrantStore
            .Setup(x =>
                x.RevokeByRefreshTokenLineageAsync(
                    "lineage-1",
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(2L)
            .Verifiable(Times.Exactly(3));
        SetupSaveChanges(ValueTask.FromException(new StoreConcurrencyException("conflict")));

        await Assert.ThrowsAsync<StoreConcurrencyException>(async () =>
            await Service.RevokeByRefreshTokenLineageAsync(
                OpenIdContext,
                "lineage-1",
                DateTimeOffset.UtcNow,
                CancellationToken.None
            )
        );
    }

    #endregion

    #region RevokeWhereAsync Tests

    [Fact]
    public async Task RevokeWhereAsync_WhenTheFirstSaveLosesARace_ReadsTheGrantsAgain()
    {
        SetupStoreManager();
        MockGrantStore
            .Setup(x =>
                x.RevokeWhereAsync(
                    It.Is<GrantFilter>(f => f.SessionId == "sid-1"),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(2L)
            .Verifiable(Times.Exactly(2));
        MockStoreManager.SetupSaveChangesFailingOnce(
            new StoreConcurrencyException("conflict"),
            Times.Exactly(2)
        );

        var result = await Service.RevokeWhereAsync(
            OpenIdContext,
            new GrantFilter { SessionId = "sid-1" },
            DateTimeOffset.UtcNow,
            CancellationToken.None
        );

        Assert.Equal(2L, result);
    }

    [Fact]
    public async Task RevokeWhereAsync_WhenEverySaveLosesARace_Throws()
    {
        SetupStoreManager();
        MockGrantStore
            .Setup(x =>
                x.RevokeWhereAsync(
                    It.Is<GrantFilter>(f => f.SessionId == "sid-1"),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(2L)
            .Verifiable(Times.Exactly(3));
        SetupSaveChanges(ValueTask.FromException(new StoreConcurrencyException("conflict")));

        await Assert.ThrowsAsync<StoreConcurrencyException>(async () =>
            await Service.RevokeWhereAsync(
                OpenIdContext,
                new GrantFilter { SessionId = "sid-1" },
                DateTimeOffset.UtcNow,
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task RevokeWhereAsync_WhenTheRevocationCommits_WritesItsJobsOnce()
    {
        IReadOnlyList<IDispatchJob> jobs = [new TestJob("job")];
        SetupStoreManager();
        MockGrantStore
            .Setup(x =>
                x.RevokeWhereAsync(
                    It.Is<GrantFilter>(f => f.SessionId == "sid-1"),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(2L)
            .Verifiable(Times.Exactly(2));
        SetupEnlistment();
        SetupTransactionalSave(new StoreConcurrencyException("conflict"));

        var result = await Service.RevokeWhereAsync(
            OpenIdContext,
            new GrantFilter { SessionId = "sid-1" },
            DateTimeOffset.UtcNow,
            jobs,
            CancellationToken.None
        );

        Assert.Equal(2L, result);
        var committed = Assert.Single(CommittedJobs);
        Assert.Equal(new TestJob("job"), committed);
    }

    [Fact]
    public async Task RevokeWhereAsync_WhenTheRevocationRollsBack_WritesNoJob()
    {
        IReadOnlyList<IDispatchJob> jobs = [new TestJob("job")];
        SetupStoreManager();
        MockGrantStore
            .Setup(x =>
                x.RevokeWhereAsync(
                    It.Is<GrantFilter>(f => f.SessionId == "sid-1"),
                    It.IsAny<DateTimeOffset>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(2L)
            .Verifiable();
        SetupEnlistment();
        SetupTransactionalSave(new InvalidOperationException("boom"));

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Service.RevokeWhereAsync(
                OpenIdContext,
                new GrantFilter { SessionId = "sid-1" },
                DateTimeOffset.UtcNow,
                jobs,
                CancellationToken.None
            )
        );

        Assert.Empty(CommittedJobs);
    }

    [Fact]
    public async Task RevokeWhereAsync_WhenTheFilterIsEmpty_Throws()
    {
        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await Service.RevokeWhereAsync(
                OpenIdContext,
                default(GrantFilter),
                DateTimeOffset.UtcNow,
                CancellationToken.None
            )
        );
    }

    #endregion

    #region UpdateExpirationAsync Tests

    [Fact]
    public async Task UpdateExpirationAsync_WhenAnotherRequestSavesFirst_Returns()
    {
        var envelope = CreateEnvelope();
        SetupLookup(envelope);
        SetupUpdate(envelope, ValueTask.CompletedTask);
        SetupSaveChanges(ValueTask.FromException(new StoreConcurrencyException("conflict")));

        await Service.UpdateExpirationAsync(
            OpenIdContext,
            CreateGrantId(),
            DateTimeOffset.UtcNow.AddHours(2),
            CancellationToken.None
        );
    }

    #endregion

    #region UpdatePayloadAsync Tests

    [Fact]
    public async Task UpdatePayloadAsync_WhenTheGrantIsActive_AppliesTheUpdateToTheStoredGrant()
    {
        var envelope = CreateEnvelope();
        var expiresWhen = DateTimeOffset.UtcNow.AddHours(2);
        string? received = null;
        SetupLookup(envelope);
        SetupDeserialize();
        SetupSerializeUpdatedPayload();
        SetupUpdate(envelope, ValueTask.CompletedTask);
        SetupSaveChanges(ValueTask.CompletedTask);

        var updated = await Service.UpdatePayloadAsync<string>(
            OpenIdContext,
            CreateGrantId(),
            grant =>
            {
                received = grant.Payload;
                return new PersistedGrantUpdate<string>
                {
                    Payload = grant.Payload,
                    ExpiresWhen = expiresWhen,
                };
            },
            CancellationToken.None
        );

        Assert.True(updated);
        Assert.Equal("payload", received);
        Assert.Equal(expiresWhen, envelope.ExpiresWhen);
        Assert.Equal("protected-updated", envelope.ProtectedPayload);
    }

    [Fact]
    public async Task UpdatePayloadAsync_WhenTheUpdateSetsNoExpiration_KeepsTheExpiration()
    {
        var envelope = CreateEnvelope();
        var expiresWhen = envelope.ExpiresWhen;
        SetupLookup(envelope);
        SetupDeserialize();
        SetupSerializeUpdatedPayload();
        SetupUpdate(envelope, ValueTask.CompletedTask);
        SetupSaveChanges(ValueTask.CompletedTask);

        var updated = await Service.UpdatePayloadAsync<string>(
            OpenIdContext,
            CreateGrantId(),
            grant => new PersistedGrantUpdate<string> { Payload = grant.Payload },
            CancellationToken.None
        );

        Assert.True(updated);
        Assert.Equal(expiresWhen, envelope.ExpiresWhen);
        Assert.Equal("protected-updated", envelope.ProtectedPayload);
    }

    [Fact]
    public async Task UpdatePayloadAsync_WhenTheUpdateMakesNoChange_ReturnsFalseWithoutSaving()
    {
        var envelope = CreateEnvelope();
        SetupLookup(envelope);
        SetupDeserialize();

        var updated = await Service.UpdatePayloadAsync<string>(
            OpenIdContext,
            CreateGrantId(),
            _ => null,
            CancellationToken.None
        );

        Assert.False(updated);
    }

    [Fact]
    public async Task UpdatePayloadAsync_WhenThePayloadIsUnreadable_ReturnsFalseWithoutSaving()
    {
        var envelope = CreateEnvelope();
        SetupLookup(envelope);
        SetupUnreadable();

        var updated = await Service.UpdatePayloadAsync<string>(
            OpenIdContext,
            CreateGrantId(),
            _ => throw new InvalidOperationException("The update must not be called."),
            CancellationToken.None
        );

        Assert.False(updated);
    }

    [Fact]
    public async Task UpdatePayloadAsync_WhenTheGrantIsRevoked_ReturnsFalseWithoutCallingTheUpdate()
    {
        var envelope = CreateEnvelope(revokedWhen: DateTimeOffset.UtcNow);
        var called = false;
        SetupLookup(envelope);

        var updated = await Service.UpdatePayloadAsync<string>(
            OpenIdContext,
            CreateGrantId(),
            grant =>
            {
                called = true;
                return new PersistedGrantUpdate<string> { Payload = grant.Payload };
            },
            CancellationToken.None
        );

        Assert.False(updated);
        Assert.False(called);
    }

    [Fact]
    public async Task UpdatePayloadAsync_WhenTheGrantIsExpired_ReturnsFalseWithoutCallingTheUpdate()
    {
        var envelope = CreateEnvelope();
        envelope.ExpiresWhen = DateTimeOffset.UtcNow.AddMinutes(-1);
        var called = false;
        SetupLookup(envelope);

        var updated = await Service.UpdatePayloadAsync<string>(
            OpenIdContext,
            CreateGrantId(),
            grant =>
            {
                called = true;
                return new PersistedGrantUpdate<string> { Payload = grant.Payload };
            },
            CancellationToken.None
        );

        Assert.False(updated);
        Assert.False(called);
    }

    [Fact]
    public async Task UpdatePayloadIncludingExpiredAsync_WhenTheGrantIsExpired_AppliesTheUpdate()
    {
        var envelope = CreateEnvelope();
        envelope.ExpiresWhen = DateTimeOffset.UtcNow.AddMinutes(-1);
        PersistedGrantStatus? received = null;
        SetupLookup(envelope);
        SetupDeserialize();
        SetupSerializeUpdatedPayload();
        SetupUpdate(envelope, ValueTask.CompletedTask);
        SetupSaveChanges(ValueTask.CompletedTask);

        var updated = await Service.UpdatePayloadIncludingExpiredAsync<string>(
            OpenIdContext,
            CreateGrantId(),
            grant =>
            {
                received = grant.Status;
                return new PersistedGrantUpdate<string> { Payload = grant.Payload };
            },
            CancellationToken.None
        );

        Assert.True(updated);
        Assert.Equal(PersistedGrantStatus.Expired, received);
        Assert.Equal("protected-updated", envelope.ProtectedPayload);
    }

    [Fact]
    public async Task UpdatePayloadIncludingExpiredAsync_WhenTheGrantIsRevoked_ReturnsFalseWithoutCallingTheUpdate()
    {
        var envelope = CreateEnvelope(revokedWhen: DateTimeOffset.UtcNow);
        envelope.ExpiresWhen = DateTimeOffset.UtcNow.AddMinutes(-1);
        var called = false;
        SetupLookup(envelope);

        var updated = await Service.UpdatePayloadIncludingExpiredAsync<string>(
            OpenIdContext,
            CreateGrantId(),
            grant =>
            {
                called = true;
                return new PersistedGrantUpdate<string> { Payload = grant.Payload };
            },
            CancellationToken.None
        );

        Assert.False(updated);
        Assert.False(called);
    }

    [Fact]
    public async Task UpdatePayloadAsync_WhenTheFirstSaveLosesARace_AppliesTheUpdateToTheGrantReadAgain()
    {
        var first = CreateEnvelope();
        var second = CreateEnvelope();
        var calls = 0;
        SetupLookupSequence(first, second);
        SetupDeserialize();
        SetupSerializeUpdatedPayload();
        MockGrantStore
            .Setup(x => x.UpdateAsync(It.IsAny<PersistedGrant>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Exactly(2));
        MockStoreManager.SetupSaveChangesFailingOnce(
            new StoreConcurrencyException("conflict"),
            Times.Exactly(2)
        );

        var updated = await Service.UpdatePayloadAsync<string>(
            OpenIdContext,
            CreateGrantId(),
            grant =>
            {
                calls++;
                return new PersistedGrantUpdate<string> { Payload = grant.Payload };
            },
            CancellationToken.None
        );

        Assert.True(updated);
        Assert.Equal(2, calls);
        Assert.Equal("protected-updated", second.ProtectedPayload);
    }

    [Fact]
    public async Task UpdatePayloadAsync_WhenEverySaveLosesARace_Throws()
    {
        SetupLookupSequence(CreateEnvelope(), CreateEnvelope(), CreateEnvelope());
        SetupDeserialize();
        SetupSerializeUpdatedPayload();
        MockGrantStore
            .Setup(x => x.UpdateAsync(It.IsAny<PersistedGrant>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Exactly(3));
        SetupSaveChanges(ValueTask.FromException(new StoreConcurrencyException("conflict")));

        await Assert.ThrowsAsync<StoreConcurrencyException>(async () =>
            await Service.UpdatePayloadAsync<string>(
                OpenIdContext,
                CreateGrantId(),
                grant => new PersistedGrantUpdate<string> { Payload = grant.Payload },
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task UpdatePayloadAsync_WhenTheChangeCommits_WritesItsJobsOnce()
    {
        var envelope = CreateEnvelope();
        SetupLookup(envelope);
        SetupDeserialize();
        SetupSerializeUpdatedPayload();
        SetupUpdate(envelope, ValueTask.CompletedTask);
        SetupEnlistment();
        SetupTransactionalSave();

        var updated = await Service.UpdatePayloadAsync<string>(
            OpenIdContext,
            CreateGrantId(),
            (grant, _) =>
            {
                var change = new PersistedGrantUpdate<string>
                {
                    Payload = grant.Payload,
                    Jobs = [new TestJob(grant.Payload)],
                };
                return ValueTask.FromResult<PersistedGrantUpdate<string>?>(change);
            },
            CancellationToken.None
        );

        Assert.True(updated);
        var committed = Assert.Single(CommittedJobs);
        Assert.Equal(new TestJob("payload"), committed);
    }

    [Fact]
    public async Task UpdatePayloadAsync_WhenTheChangeRollsBack_WritesNoJob()
    {
        var envelope = CreateEnvelope();
        SetupLookup(envelope);
        SetupDeserialize();
        SetupSerializeUpdatedPayload();
        SetupUpdate(envelope, ValueTask.CompletedTask);
        SetupEnlistment();
        SetupTransactionalSave(new InvalidOperationException("boom"));

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Service.UpdatePayloadAsync<string>(
                OpenIdContext,
                CreateGrantId(),
                grant => new PersistedGrantUpdate<string>
                {
                    Payload = grant.Payload,
                    Jobs = [new TestJob("job")],
                },
                CancellationToken.None
            )
        );

        Assert.Empty(CommittedJobs);
    }

    [Fact]
    public async Task UpdatePayloadAsync_WhenTheFirstSaveLosesARace_WritesTheJobsOfTheCommittingAttemptOnly()
    {
        var first = CreateEnvelope();
        var second = CreateEnvelope();
        var attempts = 0;
        SetupLookupSequence(first, second);
        SetupDeserialize();
        SetupSerializeUpdatedPayload();
        MockGrantStore
            .Setup(x => x.UpdateAsync(It.IsAny<PersistedGrant>(), It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Exactly(2));
        SetupEnlistment();
        SetupTransactionalSave(new StoreConcurrencyException("conflict"));

        var updated = await Service.UpdatePayloadAsync<string>(
            OpenIdContext,
            CreateGrantId(),
            (grant, _) =>
            {
                attempts++;
                var change = new PersistedGrantUpdate<string>
                {
                    Payload = grant.Payload,
                    Jobs = [new TestJob($"attempt-{attempts}")],
                };
                return ValueTask.FromResult<PersistedGrantUpdate<string>?>(change);
            },
            CancellationToken.None
        );

        Assert.True(updated);
        var committed = Assert.Single(CommittedJobs);
        Assert.Equal(new TestJob("attempt-2"), committed);
    }

    #endregion
}
