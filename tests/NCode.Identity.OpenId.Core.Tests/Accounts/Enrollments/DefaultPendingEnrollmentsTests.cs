// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Buffers;
using NCode.Coordination;
using NCode.Identity.Cryptography;
using NCode.Identity.OpenId.Accounts.Authentication.Enrollments;
using NCode.Identity.OpenId.Core.Tests.Coordination;
using NCode.Identity.OpenId.Core.Tests.Persistence;
using NCode.Identity.Secrets.Persistence.Protection;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Accounts.Enrollments;

public sealed class DefaultPendingEnrollmentsTests : BaseSignedInAccountTests, IAsyncLifetime
{
    private const string EnrollmentId = "enrollment-1";

    private static DateTimeOffset Now { get; } = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static PendingEnrollmentOwner Owner { get; } = new("totp", LocalAccountId, "session-1");
    private static byte[] Secret { get; } = [1, 2, 3, 4, 5];
    private static TimeSpan RaceTimeout { get; } = TimeSpan.FromSeconds(30);

    private FakeTimeProvider TimeProvider { get; } = new(Now);
    private FakeLogger<DefaultPendingEnrollments> Logger { get; } = new();
    private FakeSecretProtector Protector { get; } = new(SecretOwner.ForTenant(TenantId));
    private ServiceProvider CoordinationServices { get; }
    private Mock<ISecretProtectorProvider> MockProtectorProvider { get; }
    private Mock<ICryptoService> MockCryptoService { get; }
    private DefaultPendingEnrollments Enrollments { get; }

    public DefaultPendingEnrollmentsTests()
    {
        CoordinationServices = SingleNodeCoordination.CreateServiceProvider(TimeProvider);
        MockProtectorProvider = CreateStrictMock<ISecretProtectorProvider>();
        MockCryptoService = CreateStrictMock<ICryptoService>();
        Enrollments = CreateEnrollments(CoordinationServices.GetRequiredService<IRecordService>());
        SetupTenantId();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync() => await CoordinationServices.DisposeAsync();

    private DefaultPendingEnrollments CreateEnrollments(IRecordService recordService) =>
        new(
            recordService,
            SingleNodeCoordination.CreateHostOptions(),
            MockProtectorProvider.Object,
            MockCryptoService.Object,
            TimeProvider,
            Logger
        );

    private async ValueTask CreateEnrollmentAsync(CancellationToken cancellationToken)
    {
        MockCryptoService
            .Setup(x => x.GenerateKey(32, BinaryTextFormat.Base64UrlStrict))
            .Returns(EnrollmentId)
            .Verifiable();
        MockProtectorProvider
            .Setup(x =>
                x.GetProtectorAsync(
                    SecretOwner.ForTenant(TenantId),
                    It.IsAny<IReadOnlyCollection<string>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(Protector)
            .Verifiable();

        var enrollmentId = await Enrollments.CreateAsync(
            MockContext.Object,
            Owner,
            Secret,
            cancellationToken
        );

        Assert.Equal(EnrollmentId, enrollmentId);
    }

    private async ValueTask<byte[]?> RevealAsync(
        PendingEnrollmentOwner owner,
        CancellationToken cancellationToken
    )
    {
        var destination = new ArrayBufferWriter<byte>();
        var isRevealed = await Enrollments.TryRevealAsync(
            MockContext.Object,
            owner,
            EnrollmentId,
            destination,
            cancellationToken
        );
        return isRevealed ? destination.WrittenSpan.ToArray() : null;
    }

    private ValueTask<int?> CountAttemptAsync(CancellationToken cancellationToken) =>
        Enrollments.CountAttemptAsync(MockContext.Object, Owner, EnrollmentId, cancellationToken);

    private void AssertLogsTheUnreadRecord()
    {
        var record = Assert.Single(Logger.Collector.GetSnapshot());
        Assert.Equal(40004, record.Id.Id);
        Assert.Equal(LogLevel.Warning, record.Level);
    }

    // Enrollments over a store whose record holds this value. The strict mock refuses every write of it.
    private DefaultPendingEnrollments CreateEnrollmentsOverRecord(byte[] value)
    {
        var mockRecordService = CreateStrictMock<IRecordService>();
        mockRecordService
            .Setup(x =>
                x.ReadAsync(It.IsAny<CoordinationKey>(), null, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(
                (CoordinationKey key, OperationOptions? _, CancellationToken _) =>
                    new StoredRecord(key, value, new Revision(1))
            )
            .Verifiable();
        return CreateEnrollments(mockRecordService.Object);
    }

    // Enrollments over a store that still holds the record of an enrollment this node's clock has ended.
    private DefaultPendingEnrollments CreateEnrollmentsOverEndedRecord()
    {
        var value = JsonSerializer.SerializeToUtf8Bytes(
            new PendingEnrollmentState("envelope", Attempts: 0, Now),
            PendingEnrollmentJsonContext.Default.PendingEnrollmentState
        );
        return CreateEnrollmentsOverRecord(value);
    }

    // The records of the provider behind a gate: the first reads, one of each racing call, are held until each of them
    // has its record, so every racing call swaps the same revision and all but one lose.
    private IRecordService CreateRacingRecords(int racers, Times reads)
    {
        var inner = CoordinationServices.GetRequiredService<IRecordService>();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readCount = 0;
        var mockRecordService = CreateStrictMock<IRecordService>();
        mockRecordService
            .Setup(x =>
                x.ReadAsync(It.IsAny<CoordinationKey>(), null, It.IsAny<CancellationToken>())
            )
            .Returns(
                async (
                    CoordinationKey key,
                    OperationOptions? options,
                    CancellationToken cancellationToken
                ) =>
                {
                    var stored = await inner.ReadAsync(key, options, cancellationToken);
                    if (Interlocked.Increment(ref readCount) == racers)
                        gate.SetResult();

                    await gate.Task;
                    return stored;
                }
            )
            .Verifiable(reads);
        mockRecordService
            .Setup(x =>
                x.CompareAndSwapAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<Revision>(),
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<RecordLifetime>(),
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                (
                    CoordinationKey key,
                    Revision revision,
                    ReadOnlyMemory<byte> value,
                    RecordLifetime lifetime,
                    OperationOptions? options,
                    CancellationToken cancellationToken
                ) =>
                    inner.CompareAndSwapAsync(
                        key,
                        revision,
                        value,
                        lifetime,
                        options,
                        cancellationToken
                    )
            )
            .Verifiable();
        return mockRecordService.Object;
    }

    #region CreateAsync Tests

    [Fact]
    public async Task CreateAsync_Always_ProtectsTheSecretForItsAccountKindAndHandle()
    {
        await CreateEnrollmentAsync(CancellationToken.None);

        Assert.Equal(
            SecretProtectionContext.ForAccountCredential(LocalAccountId, "totp", EnrollmentId),
            Assert.Single(Protector.Contexts).Value
        );
    }

    [Fact]
    public async Task CreateAsync_HandleExists_Throws()
    {
        await CreateEnrollmentAsync(CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await CreateEnrollmentAsync(CancellationToken.None)
        );
    }

    #endregion

    #region TryRevealAsync Tests

    [Fact]
    public async Task TryRevealAsync_ItsOwnerJustBeforeTenMinutes_WritesTheSecret()
    {
        await CreateEnrollmentAsync(CancellationToken.None);
        TimeProvider.Advance(TimeSpan.FromMinutes(10) - TimeSpan.FromTicks(1));

        var secret = await RevealAsync(Owner, CancellationToken.None);

        Assert.Equal(Secret, secret);
    }

    [Theory]
    [InlineData("passkey", LocalAccountId, "session-1")]
    [InlineData("totp", "account-2", "session-1")]
    [InlineData("totp", LocalAccountId, "session-2")]
    public async Task TryRevealAsync_AnotherOwner_ReturnsFalse(
        string kind,
        string localAccountId,
        string bindingId
    )
    {
        await CreateEnrollmentAsync(CancellationToken.None);
        var owner = new PendingEnrollmentOwner(kind, localAccountId, bindingId);

        var secret = await RevealAsync(owner, CancellationToken.None);

        Assert.Null(secret);
    }

    [Fact]
    public async Task TryRevealAsync_AtTenMinutes_ReturnsFalse()
    {
        await CreateEnrollmentAsync(CancellationToken.None);
        TimeProvider.Advance(TimeSpan.FromMinutes(10));

        var secret = await RevealAsync(Owner, CancellationToken.None);

        Assert.Null(secret);
    }

    [Fact]
    public async Task TryRevealAsync_MasterKeyGone_LogsItAndReturnsFalse()
    {
        await CreateEnrollmentAsync(CancellationToken.None);
        MockProtectorProvider
            .Setup(x =>
                x.GetProtectorAsync(
                    SecretOwner.ForTenant(TenantId),
                    It.Is<IReadOnlyCollection<string>>(values => values.Count == 1),
                    It.IsAny<CancellationToken>()
                )
            )
            .Throws<CryptographicException>()
            .Verifiable();

        var secret = await RevealAsync(Owner, CancellationToken.None);

        Assert.Null(secret);
        AssertLogsTheUnreadRecord();
    }

    // The first two texts hold no member, and each other text lacks one. A record without its attempts would restart
    // the limit on guesses if it were read as none.
    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"attempts":1,"expires_when":"2027-01-01T12:01:00+00:00"}""")]
    [InlineData("""{"protected_secret":"envelope","expires_when":"2027-01-01T12:01:00+00:00"}""")]
    [InlineData("""{"protected_secret":"envelope","attempts":1}""")]
    public async Task TryRevealAsync_RecordLacksAMember_LogsItAndReturnsFalse(string text)
    {
        var enrollments = CreateEnrollmentsOverRecord(SecureEncoding.UTF8.GetBytes(text));

        var isRevealed = await enrollments.TryRevealAsync(
            MockContext.Object,
            Owner,
            EnrollmentId,
            new ArrayBufferWriter<byte>(),
            CancellationToken.None
        );

        Assert.False(isRevealed);
        AssertLogsTheUnreadRecord();
    }

    [Fact]
    public async Task TryRevealAsync_EndedEnrollmentTheStoreStillHolds_ReturnsFalse()
    {
        var enrollments = CreateEnrollmentsOverEndedRecord();

        var isRevealed = await enrollments.TryRevealAsync(
            MockContext.Object,
            Owner,
            EnrollmentId,
            new ArrayBufferWriter<byte>(),
            CancellationToken.None
        );

        Assert.False(isRevealed);
        Assert.Empty(Logger.Collector.GetSnapshot());
    }

    #endregion

    #region CountAttemptAsync Tests

    [Fact]
    public async Task CountAttemptAsync_FiveResponses_CountsDownAndThenEnds()
    {
        await CreateEnrollmentAsync(CancellationToken.None);

        var remaining = new List<int?>();
        for (var attempt = 0; attempt < 6; attempt++)
            remaining.Add(await CountAttemptAsync(CancellationToken.None));

        Assert.Equal([4, 3, 2, 1, 0, null], remaining);
    }

    [Fact]
    public async Task CountAttemptAsync_NoEnrollment_ReturnsNull()
    {
        Assert.Null(await CountAttemptAsync(CancellationToken.None));
    }

    [Fact]
    public async Task CountAttemptAsync_EndedEnrollmentTheStoreStillHolds_CountsNothing()
    {
        var enrollments = CreateEnrollmentsOverEndedRecord();

        var remaining = await enrollments.CountAttemptAsync(
            MockContext.Object,
            Owner,
            EnrollmentId,
            CancellationToken.None
        );

        Assert.Null(remaining);
    }

    [Fact]
    public async Task CountAttemptAsync_RacingResponses_CountsEachOne()
    {
        await CreateEnrollmentAsync(CancellationToken.None);

        // Each call reads the enrollment once, and each of the seven that lose the first swap reads it again.
        var enrollments = CreateEnrollments(CreateRacingRecords(racers: 8, Times.AtLeast(15)));
        var calls = Enumerable
            .Range(0, 8)
            .Select(_ =>
                enrollments
                    .CountAttemptAsync(
                        MockContext.Object,
                        Owner,
                        EnrollmentId,
                        CancellationToken.None
                    )
                    .AsTask()
            );

        var counts = await Task.WhenAll(calls).WaitAsync(RaceTimeout);

        Assert.Equal(5, counts.Count(count => count is not null));
        Assert.Equal([0, 1, 2, 3, 4], counts.OfType<int>().Order());
    }

    [Fact]
    public async Task CountAttemptAsync_LostSwap_ReadsTheEnrollmentAgain()
    {
        var state = new PendingEnrollmentState("envelope", 0, Now + TimeSpan.FromMinutes(1));
        var value = JsonSerializer.SerializeToUtf8Bytes(
            state,
            PendingEnrollmentJsonContext.Default.PendingEnrollmentState
        );
        var mockRecordService = CreateStrictMock<IRecordService>();
        mockRecordService
            .Setup(x =>
                x.ReadAsync(It.IsAny<CoordinationKey>(), null, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(
                (CoordinationKey key, OperationOptions? _, CancellationToken _) =>
                    new StoredRecord(key, value, new Revision(1))
            )
            .Verifiable(Times.Exactly(2));
        var swaps = 0;
        mockRecordService
            .Setup(x =>
                x.CompareAndSwapAsync(
                    It.IsAny<CoordinationKey>(),
                    new Revision(1),
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<RecordLifetime>(),
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(() =>
                ++swaps == 1
                    ? RecordWriteResult.Conflict
                    : RecordWriteResult.Written(new Revision(2))
            )
            .Verifiable(Times.Exactly(2));
        var enrollments = CreateEnrollments(mockRecordService.Object);

        var remaining = await enrollments.CountAttemptAsync(
            MockContext.Object,
            Owner,
            EnrollmentId,
            CancellationToken.None
        );

        Assert.Equal(4, remaining);
    }

    [Fact]
    public async Task CountAttemptAsync_EachSwapLost_ReturnsNullAfterFiveReads()
    {
        var state = new PendingEnrollmentState("envelope", 0, Now + TimeSpan.FromMinutes(1));
        var value = JsonSerializer.SerializeToUtf8Bytes(
            state,
            PendingEnrollmentJsonContext.Default.PendingEnrollmentState
        );
        var mockRecordService = CreateStrictMock<IRecordService>();
        mockRecordService
            .Setup(x =>
                x.ReadAsync(It.IsAny<CoordinationKey>(), null, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(
                (CoordinationKey key, OperationOptions? _, CancellationToken _) =>
                    new StoredRecord(key, value, new Revision(1))
            )
            .Verifiable(Times.Exactly(5));
        mockRecordService
            .Setup(x =>
                x.CompareAndSwapAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<Revision>(),
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<RecordLifetime>(),
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(RecordWriteResult.Conflict)
            .Verifiable(Times.Exactly(5));
        var enrollments = CreateEnrollments(mockRecordService.Object);

        var remaining = await enrollments.CountAttemptAsync(
            MockContext.Object,
            Owner,
            EnrollmentId,
            CancellationToken.None
        );

        Assert.Null(remaining);
    }

    #endregion

    #region TakeAsync Tests

    [Fact]
    public async Task TakeAsync_Twice_EndsTheEnrollmentOnce()
    {
        await CreateEnrollmentAsync(CancellationToken.None);

        var first = await Enrollments.TakeAsync(
            MockContext.Object,
            Owner,
            EnrollmentId,
            CancellationToken.None
        );
        var second = await Enrollments.TakeAsync(
            MockContext.Object,
            Owner,
            EnrollmentId,
            CancellationToken.None
        );

        Assert.True(first);
        Assert.False(second);
        Assert.Null(await RevealAsync(Owner, CancellationToken.None));
    }

    #endregion
}
