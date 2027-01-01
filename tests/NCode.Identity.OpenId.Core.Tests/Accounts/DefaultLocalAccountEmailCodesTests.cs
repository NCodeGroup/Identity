// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Buffers;
using NCode.Coordination;
using NCode.Identity.Coordination;
using NCode.Identity.Cryptography;
using NCode.Identity.Mail;
using NCode.Identity.OpenId.Accounts.Authentication.EmailCodes;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Authentication.Coordination;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Core.Tests.Coordination;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Settings;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Accounts;

public class DefaultLocalAccountEmailCodesTests : BaseTests, IAsyncLifetime
{
    private const string TenantId = "tenant-1";
    private const string LocalAccountId = "account-1";
    private const string Email = "user@example.com";
    private const string FlowId = "flow-1";
    private const string Code = "123456";
    private const string Purpose = EmailCodePurposes.ResetPassword;

    private static DateTimeOffset Now { get; } = new(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);
    private static TimeSpan Lifetime { get; } = TimeSpan.FromMinutes(10);
    private static TimeSpan SendsWindow { get; } = TimeSpan.FromHours(1);

    private static Keyspace TenantKeyspace { get; } = new(SingleNodeCoordination.Cluster, TenantId);

    private Mock<IRecordService> MockRecordService { get; }
    private Mock<ICounterService> MockCounterService { get; }
    private Mock<IMailSender> MockMailSender { get; }
    private Mock<ICryptoService> MockCryptoService { get; }
    private FakeTimeProvider TimeProvider { get; } = new(Now);
    private FakeLogger<DefaultLocalAccountEmailCodes> Logger { get; } = new();
    private ServiceProvider CoordinationServices { get; }
    private DefaultLocalAccountEmailCodes EmailCodes { get; }

    public DefaultLocalAccountEmailCodesTests()
    {
        MockRecordService = CreateStrictMock<IRecordService>();
        MockCounterService = CreateStrictMock<ICounterService>();
        MockMailSender = CreateStrictMock<IMailSender>();
        MockCryptoService = CreateStrictMock<ICryptoService>();
        CoordinationServices = SingleNodeCoordination.CreateServiceProvider(TimeProvider);
        var hostOptions = SingleNodeCoordination.CreateHostOptions();
        EmailCodes = new DefaultLocalAccountEmailCodes(
            MockRecordService.Object,
            MockCounterService.Object,
            hostOptions,
            MockMailSender.Object,
            MockCryptoService.Object,
            TimeProvider,
            Logger
        );
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await CoordinationServices.DisposeAsync();
    }

    #region Scaffolding

    private static CoordinationKey FlowKey { get; } =
        DefaultLocalAccountEmailCodes.CreateFlowKey(TenantKeyspace, Purpose, FlowId);

    private static CoordinationKey SendsKey { get; } =
        CoordinationKeys.Create(
            TenantKeyspace,
            DefaultLocalAccountEmailCodes.SendsKeyPurpose,
            Purpose,
            LocalAccountId
        );

    private void AssertLogsTheUnreadRecord()
    {
        var record = Assert.Single(Logger.Collector.GetSnapshot());
        Assert.Equal(40005, record.Id.Id);
        Assert.Equal(LogLevel.Warning, record.Level);
    }

    private Mock<OpenIdContext> CreateContext(Mock<IReadOnlySettingCollection>? mockSettings)
    {
        var mockTenant = CreateStrictMock<OpenIdTenant>();
        mockTenant.Setup(x => x.TenantId).Returns(TenantId).Verifiable();

        if (mockSettings is not null)
        {
            var mockProvider = CreateStrictMock<IReadOnlySettingCollectionProvider>();
            mockProvider.Setup(x => x.Collection).Returns(mockSettings.Object).Verifiable();
            mockTenant.Setup(x => x.SettingsProvider).Returns(mockProvider.Object).Verifiable();
        }

        var mockContext = CreateStrictMock<OpenIdContext>();
        mockContext.Setup(x => x.Tenant).Returns(mockTenant.Object).Verifiable();
        return mockContext;
    }

    private Mock<IReadOnlySettingCollection> CreateSettings(int sendsPerHour)
    {
        var mockSettings = CreateStrictMock<IReadOnlySettingCollection>();
        mockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.EmailCodeSendsPerHour))
            .Returns(sendsPerHour)
            .Verifiable();
        return mockSettings;
    }

    private static RecordWriteResult WriteResult(bool written)
    {
        var revision = new Revision(1);
        return written ? RecordWriteResult.Written(revision) : RecordWriteResult.Conflict;
    }

    private void SetupIncrement(CoordinationKey key, TimeSpan timeToLive, long count)
    {
        var expected = new TimeToLive(timeToLive);
        MockCounterService
            .Setup(x => x.IncrementAsync(key, 1, expected, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(count)
            .Verifiable();
    }

    private void SetupSends(long count) => SetupIncrement(SendsKey, SendsWindow, count);

    private void SetupCreate(
        CoordinationKey key,
        TimeSpan timeToLive,
        bool written,
        Action<byte[]>? onCreate = null
    )
    {
        var expected = new TimeToLive(timeToLive);
        var result = WriteResult(written);
        MockRecordService
            .Setup(x =>
                x.CreateAsync(
                    key,
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.Is<RecordLifetime>(lifetime => lifetime.TimeToLive == expected),
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<
                CoordinationKey,
                ReadOnlyMemory<byte>,
                RecordLifetime,
                OperationOptions?,
                CancellationToken
            >(
                (_, value, _, _, _) =>
                {
                    var created = value.ToArray();
                    onCreate?.Invoke(created);
                }
            )
            .ReturnsAsync(result)
            .Verifiable();
    }

    private static PersistedLocalAccount Account() =>
        new()
        {
            TenantId = TenantId,
            ConnectionId = LocalAccountStoreSetup.ConnectionId,
            LocalAccountId = LocalAccountId,
            UserName = "user",
            DisplayName = "Display Name",
            Email = Email,
            EmailVerified = false,
            IsEnabled = true,
            Claims = [],
            ConcurrencyToken = string.Empty,
        };

    private static EmailCodeHash HashOf(string flowId, string code)
    {
        var hash = default(EmailCodeHash);
        DefaultLocalAccountEmailCodes.HashCode(flowId, code, hash);
        return hash;
    }

    private static bool SameHash(EmailCodeHash left, EmailCodeHash right)
    {
        ReadOnlySpan<byte> leftBytes = left;
        ReadOnlySpan<byte> rightBytes = right;
        return leftBytes.SequenceEqual(rightBytes);
    }

    private static byte[] Serialize(int attempts) =>
        JsonSerializer.SerializeToUtf8Bytes(
            new EmailCodeState(
                LocalAccountStoreSetup.ConnectionId,
                LocalAccountId,
                Email,
                HashOf(FlowId, Code),
                attempts,
                Now + Lifetime
            ),
            EmailCodeJsonContext.Default.EmailCodeState
        );

    private static EmailCodeState Deserialize(byte[] bytes) =>
        JsonSerializer.Deserialize(bytes, EmailCodeJsonContext.Default.EmailCodeState)!;

    private static StoredRecord Stored(byte[] bytes, long revision)
    {
        var storedRevision = new Revision(revision);
        return new StoredRecord(FlowKey, bytes, storedRevision);
    }

    private void SetupGet(byte[]? bytes, long revision = 3)
    {
        var stored = bytes is null ? null : Stored(bytes, revision);
        MockRecordService
            .Setup(x => x.ReadAsync(FlowKey, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(stored)
            .Verifiable();
    }

    private void SetupReplace(long version, bool replaced, Action<byte[]>? onReplace = null)
    {
        var expectedRevision = new Revision(version);
        var expectedTimeToLive = new TimeToLive(Lifetime);
        var result = WriteResult(replaced);
        MockRecordService
            .Setup(x =>
                x.CompareAndSwapAsync(
                    FlowKey,
                    expectedRevision,
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.Is<RecordLifetime>(lifetime => lifetime.TimeToLive == expectedTimeToLive),
                    null,
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<
                CoordinationKey,
                Revision,
                ReadOnlyMemory<byte>,
                RecordLifetime,
                OperationOptions?,
                CancellationToken
            >(
                (_, _, value, _, _, _) =>
                {
                    var replaced = value.ToArray();
                    onReplace?.Invoke(replaced);
                }
            )
            .ReturnsAsync(result)
            .Verifiable();
    }

    private void SetupRemove()
    {
        var serialized = Serialize(DefaultLocalAccountEmailCodes.MaxAttempts);
        var taken = Stored(serialized, revision: 4);
        MockRecordService
            .Setup(x => x.TakeAsync(FlowKey, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(taken)
            .Verifiable();
    }

    #endregion

    #region SendAsync Tests

    [Fact]
    public async Task SendAsync_WithinTheHourlyLimit_StoresOnlyAHashOfTheCodeAndMailsIt()
    {
        var mockSettings = CreateSettings(sendsPerHour: 5);
        mockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.EmailCodeLifetime))
            .Returns(Lifetime)
            .Verifiable();
        mockSettings
            .Setup(x => x.GetValue(InteractiveSettingKeys.BrandingDisplayName))
            .Returns("Acme")
            .Verifiable();
        var mockContext = CreateContext(mockSettings);
        SetupSends(count: 5);
        MockCryptoService
            .Setup(x => x.GenerateKey(32, BinaryTextFormat.Base64UrlStrict))
            .Returns(FlowId)
            .Verifiable();

        byte[]? storedBytes = null;
        SetupCreate(FlowKey, Lifetime, written: true, onCreate: bytes => storedBytes = bytes);

        LocalAccountCodeMail? mail = null;
        MockMailSender
            .Setup(x =>
                x.SendAsync(It.IsAny<LocalAccountCodeMail>(), It.IsAny<CancellationToken>())
            )
            .Callback<LocalAccountCodeMail, CancellationToken>((sent, _) => mail = sent)
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var flowId = await EmailCodes.SendAsync(
            mockContext.Object,
            Purpose,
            Account(),
            LocalAccountMailComposerTests.CreateLocale(),
            CancellationToken.None
        );

        Assert.Equal(FlowId, flowId);
        Assert.NotNull(mail);
        Assert.Equal(Email, mail.To);
        Assert.Equal("Acme", mail.FromDisplayName);
        Assert.Equal("Reset subject", mail.Subject);
        Assert.Equal("Reset {0} within {1} minutes", mail.BodyFormat);
        Assert.Equal("fr", mail.LanguageTag);
        Assert.Equal(10, mail.LifetimeMinutes);
        Assert.InRange(mail.Code, 0, 999_999);

        Assert.NotNull(storedBytes);
        var state = Deserialize(storedBytes);
        Assert.Equal(LocalAccountId, state.LocalAccountId);
        Assert.Equal(Email, state.Email);
        Assert.Equal(0, state.Attempts);
        Assert.Equal(Now + Lifetime, state.ExpiresWhen);
        var code = mail.Code.ToString("D6", CultureInfo.InvariantCulture);
        var expectedHash = HashOf(FlowId, code);
        var sameHash = SameHash(expectedHash, state.CodeHash);
        Assert.True(sameHash);
    }

    [Theory]
    [InlineData(EmailCodePurposes.VerifyEmail, "Verify subject", "Verify {0} within {1} minutes")]
    [InlineData(EmailCodePurposes.ResetPassword, "Reset subject", "Reset {0} within {1} minutes")]
    [InlineData(EmailCodePurposes.SignIn, "Sign-in subject", "Sign in {0} within {1} minutes")]
    public async Task SendAsync_ForEachPurpose_QueuesItsSubjectAndBodyFormat(
        string purpose,
        string expectedSubject,
        string expectedBodyFormat
    )
    {
        var flowLifetime = TimeSpan.FromSeconds(90);
        var mockSettings = CreateSettings(sendsPerHour: 5);
        mockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.EmailCodeLifetime))
            .Returns(flowLifetime)
            .Verifiable();
        mockSettings
            .Setup(x => x.GetValue(InteractiveSettingKeys.BrandingDisplayName))
            .Returns(string.Empty)
            .Verifiable();
        var mockContext = CreateContext(mockSettings);
        var sendsKey = CoordinationKeys.Create(
            TenantKeyspace,
            DefaultLocalAccountEmailCodes.SendsKeyPurpose,
            purpose,
            LocalAccountId
        );
        SetupIncrement(sendsKey, SendsWindow, count: 1);
        MockCryptoService
            .Setup(x => x.GenerateKey(32, BinaryTextFormat.Base64UrlStrict))
            .Returns(FlowId)
            .Verifiable();
        var flowKey = DefaultLocalAccountEmailCodes.CreateFlowKey(TenantKeyspace, purpose, FlowId);
        SetupCreate(flowKey, flowLifetime, written: true);

        LocalAccountCodeMail? mail = null;
        MockMailSender
            .Setup(x =>
                x.SendAsync(It.IsAny<LocalAccountCodeMail>(), It.IsAny<CancellationToken>())
            )
            .Callback<LocalAccountCodeMail, CancellationToken>((sent, _) => mail = sent)
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        await EmailCodes.SendAsync(
            mockContext.Object,
            purpose,
            Account(),
            LocalAccountMailComposerTests.CreateLocale(),
            CancellationToken.None
        );

        Assert.NotNull(mail);
        Assert.Equal(expectedSubject, mail.Subject);
        Assert.Equal(expectedBodyFormat, mail.BodyFormat);
        Assert.Null(mail.FromDisplayName);
        Assert.Equal(2, mail.LifetimeMinutes);
    }

    [Fact]
    public async Task SendAsync_PastTheHourlyLimit_SendsNothing()
    {
        var mockSettings = CreateSettings(sendsPerHour: 5);
        var mockContext = CreateContext(mockSettings);
        SetupSends(count: 6);

        var flowId = await EmailCodes.SendAsync(
            mockContext.Object,
            Purpose,
            Account(),
            LocalAccountMailComposerTests.CreateLocale(),
            CancellationToken.None
        );

        Assert.Null(flowId);
    }

    [Fact]
    public async Task SendAsync_WhenTheFlowHandleExists_Throws()
    {
        var mockSettings = CreateSettings(sendsPerHour: 5);
        mockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.EmailCodeLifetime))
            .Returns(Lifetime)
            .Verifiable();
        var mockContext = CreateContext(mockSettings);
        SetupSends(count: 1);
        MockCryptoService
            .Setup(x => x.GenerateKey(32, BinaryTextFormat.Base64UrlStrict))
            .Returns(FlowId)
            .Verifiable();
        SetupCreate(FlowKey, Lifetime, written: false);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await EmailCodes.SendAsync(
                mockContext.Object,
                Purpose,
                Account(),
                LocalAccountMailComposerTests.CreateLocale(),
                CancellationToken.None
            )
        );

        MockMailSender.VerifyNoOtherCalls();
    }

    #endregion

    #region SendDecoyAsync Tests

    private static CoordinationKey DecoyKeyFor(string loweredIdentifier)
    {
        var identifierBytes = SecureEncoding.UTF8.GetBytes(loweredIdentifier);
        var identifierDigest = SHA256.HashData(identifierBytes);
        var identifierHash = BinaryTextEncoding.EncodeToString(
            identifierDigest,
            BinaryTextFormat.HexUpper
        );
        return CoordinationKeys.Create(
            TenantKeyspace,
            DefaultLocalAccountEmailCodes.DecoySendsKeyPurpose,
            Purpose,
            identifierHash
        );
    }

    private static TimeSpan DecoyLifetime { get; } = DefaultLocalAccountEmailCodes.DecoyLifetime;

    private static DateTimeOffset DecoyExpiry { get; } = Now + DecoyLifetime;

    [Fact]
    public async Task SendDecoyAsync_Always_StoresAFlowNoCodeVerifiesAndSendsNoMail()
    {
        var mockContext = CreateContext(mockSettings: null);
        var decoyKey = DecoyKeyFor("user");
        SetupIncrement(decoyKey, DecoyLifetime, count: 1);
        MockCryptoService
            .Setup(x => x.GenerateKey(32, BinaryTextFormat.Base64UrlStrict))
            .Returns(FlowId)
            .Verifiable();

        byte[]? storedBytes = null;
        SetupCreate(FlowKey, DecoyLifetime, written: true, onCreate: bytes => storedBytes = bytes);

        var flowId = await EmailCodes.SendDecoyAsync(
            mockContext.Object,
            Purpose,
            "User",
            CancellationToken.None
        );

        Assert.Equal(FlowId, flowId);
        Assert.NotNull(storedBytes);
        var state = Deserialize(storedBytes);
        Assert.Equal(0, state.Attempts);
        Assert.Equal(DecoyExpiry, state.ExpiresWhen);
        for (var number = 0; number < 1_000; ++number)
        {
            var code = number.ToString("D6", CultureInfo.InvariantCulture);
            var guessHash = HashOf(FlowId, code);
            var sameHash = SameHash(guessHash, state.CodeHash);
            Assert.False(sameHash);
        }

        MockMailSender.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task SendDecoyAsync_Always_CountsUnderAKeyOfItsOwn()
    {
        var mockContext = CreateContext(mockSettings: null);
        var decoyKey = DecoyKeyFor("user");
        SetupIncrement(decoyKey, DecoyLifetime, count: 1);
        MockCryptoService
            .Setup(x => x.GenerateKey(32, BinaryTextFormat.Base64UrlStrict))
            .Returns(FlowId)
            .Verifiable();
        SetupCreate(FlowKey, DecoyLifetime, written: true);

        await EmailCodes.SendDecoyAsync(
            mockContext.Object,
            Purpose,
            "USER",
            CancellationToken.None
        );

        Assert.NotEqual(SendsKey, decoyKey);
        MockCounterService.Verify(
            x =>
                x.IncrementAsync(
                    SendsKey,
                    It.IsAny<long>(),
                    It.IsAny<TimeToLive>(),
                    It.IsAny<OperationOptions?>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
        MockCounterService.Verify(
            x =>
                x.IncrementAsync(
                    decoyKey,
                    It.IsAny<long>(),
                    It.IsAny<TimeToLive>(),
                    It.IsAny<OperationOptions?>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task SendDecoyAsync_Always_ExpiresItsEntriesWithinAMinute()
    {
        var mockContext = CreateContext(mockSettings: null);
        var oneMinute = TimeSpan.FromMinutes(1);
        var decoyKey = DecoyKeyFor("user");
        SetupIncrement(decoyKey, oneMinute, count: 1);
        MockCryptoService
            .Setup(x => x.GenerateKey(32, BinaryTextFormat.Base64UrlStrict))
            .Returns(FlowId)
            .Verifiable();

        byte[]? storedBytes = null;
        SetupCreate(FlowKey, oneMinute, written: true, onCreate: bytes => storedBytes = bytes);

        await EmailCodes.SendDecoyAsync(
            mockContext.Object,
            Purpose,
            "user",
            CancellationToken.None
        );

        var latest = Now + oneMinute;
        Assert.NotNull(storedBytes);
        var state = Deserialize(storedBytes);
        Assert.Equal(latest, state.ExpiresWhen);
    }

    [Fact]
    public async Task SendDecoyAsync_WhenTheFlowHandleExists_Throws()
    {
        var mockContext = CreateContext(mockSettings: null);
        var decoyKey = DecoyKeyFor("user");
        SetupIncrement(decoyKey, DecoyLifetime, count: 1);
        MockCryptoService
            .Setup(x => x.GenerateKey(32, BinaryTextFormat.Base64UrlStrict))
            .Returns(FlowId)
            .Verifiable();
        SetupCreate(FlowKey, DecoyLifetime, written: false);

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await EmailCodes.SendDecoyAsync(
                mockContext.Object,
                Purpose,
                "user",
                CancellationToken.None
            )
        );
    }

    #endregion

    #region AddDecoyFlowAsync Tests

    [Fact]
    public async Task AddDecoyFlowAsync_Always_StoresAFlowNoCodeVerifiesWithoutCounting()
    {
        var mockContext = CreateContext(mockSettings: null);
        MockCryptoService
            .Setup(x => x.GenerateKey(32, BinaryTextFormat.Base64UrlStrict))
            .Returns(FlowId)
            .Verifiable();

        byte[]? storedBytes = null;
        SetupCreate(FlowKey, DecoyLifetime, written: true, onCreate: bytes => storedBytes = bytes);

        var flowId = await EmailCodes.AddDecoyFlowAsync(
            mockContext.Object,
            Purpose,
            CancellationToken.None
        );

        Assert.Equal(FlowId, flowId);
        Assert.NotNull(storedBytes);
        var state = Deserialize(storedBytes);
        Assert.Equal(string.Empty, state.LocalAccountId);
        Assert.Equal(string.Empty, state.Email);
        Assert.Equal(0, state.Attempts);
        Assert.Equal(DecoyExpiry, state.ExpiresWhen);
        for (var number = 0; number < 1_000; ++number)
        {
            var code = number.ToString("D6", CultureInfo.InvariantCulture);
            var guessHash = HashOf(FlowId, code);
            var sameHash = SameHash(guessHash, state.CodeHash);
            Assert.False(sameHash);
        }

        MockCounterService.VerifyNoOtherCalls();
        MockMailSender.VerifyNoOtherCalls();
    }

    #endregion

    #region VerifyAsync Tests

    [Fact]
    public async Task VerifyAsync_WhenTheCodeIsRight_ReturnsTheAccountAndTheAddress()
    {
        var mockContext = CreateContext(mockSettings: null);
        SetupGet(Serialize(attempts: 2));
        SetupReplace(version: 3, replaced: true);

        using var code = Secret.Create(Code.AsSpan());
        var match = await EmailCodes.VerifyAsync(
            mockContext.Object,
            new EmailCodeFlow(Purpose, FlowId),
            code,
            CancellationToken.None
        );

        Assert.NotNull(match);
        Assert.Equal(LocalAccountId, match.LocalAccountId);
        Assert.Equal(Email, match.Email);
    }

    [Fact]
    public async Task VerifyAsync_Always_CountsTheGuessBeforeJudgingIt()
    {
        var mockContext = CreateContext(mockSettings: null);
        SetupGet(Serialize(attempts: 2));

        byte[]? replacedBytes = null;
        SetupReplace(version: 3, replaced: true, onReplace: bytes => replacedBytes = bytes);

        using var code = Secret.Create(Code.AsSpan());
        var match = await EmailCodes.VerifyAsync(
            mockContext.Object,
            new EmailCodeFlow(Purpose, FlowId),
            code,
            CancellationToken.None
        );

        Assert.NotNull(match);
        Assert.NotNull(replacedBytes);
        var replacedState = Deserialize(replacedBytes);
        Assert.Equal(3, replacedState.Attempts);
        var expectedRevision = new Revision(3);
        MockRecordService.Verify(
            x =>
                x.CompareAndSwapAsync(
                    FlowKey,
                    expectedRevision,
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<RecordLifetime>(),
                    null,
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
    }

    [Fact]
    public async Task VerifyAsync_WithAWrongCode_CountsTheAttempt()
    {
        var mockContext = CreateContext(mockSettings: null);
        SetupGet(Serialize(attempts: 2));

        byte[]? replacedBytes = null;
        SetupReplace(version: 3, replaced: true, onReplace: bytes => replacedBytes = bytes);

        using var code = Secret.Create("000000".AsSpan());
        var accountId = await EmailCodes.VerifyAsync(
            mockContext.Object,
            new EmailCodeFlow(Purpose, FlowId),
            code,
            CancellationToken.None
        );

        Assert.Null(accountId);
        Assert.NotNull(replacedBytes);
        var state = Deserialize(replacedBytes);
        Assert.Equal(3, state.Attempts);
        Assert.Equal(LocalAccountId, state.LocalAccountId);
    }

    [Fact]
    public async Task VerifyAsync_WhenTheFlowHasUsedItsAttempts_RefusesTheRightCodeAndEndsTheFlow()
    {
        var mockContext = CreateContext(mockSettings: null);
        SetupGet(Serialize(attempts: DefaultLocalAccountEmailCodes.MaxAttempts));
        SetupRemove();

        using var code = Secret.Create(Code.AsSpan());
        var match = await EmailCodes.VerifyAsync(
            mockContext.Object,
            new EmailCodeFlow(Purpose, FlowId),
            code,
            CancellationToken.None
        );

        Assert.Null(match);
        MockRecordService.Verify(
            x =>
                x.CompareAndSwapAsync(
                    It.IsAny<CoordinationKey>(),
                    It.IsAny<Revision>(),
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<RecordLifetime>(),
                    It.IsAny<OperationOptions?>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Never
        );
    }

    [Fact]
    public async Task VerifyAsync_WhenAnotherGuessChangedTheFlow_ReadsItAgainAndCountsAtTheNewVersion()
    {
        var mockContext = CreateContext(mockSettings: null);
        var firstSerialized = Serialize(attempts: 1);
        var secondSerialized = Serialize(attempts: 2);
        var firstRead = Stored(firstSerialized, revision: 3);
        var secondRead = Stored(secondSerialized, revision: 4);
        MockRecordService
            .SetupSequence(x => x.ReadAsync(FlowKey, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(firstRead)
            .ReturnsAsync(secondRead);
        SetupReplace(version: 3, replaced: false);

        byte[]? replacedBytes = null;
        SetupReplace(version: 4, replaced: true, onReplace: bytes => replacedBytes = bytes);

        using var code = Secret.Create(Code.AsSpan());
        var match = await EmailCodes.VerifyAsync(
            mockContext.Object,
            new EmailCodeFlow(Purpose, FlowId),
            code,
            CancellationToken.None
        );

        Assert.NotNull(match);
        Assert.NotNull(replacedBytes);
        var replacedState = Deserialize(replacedBytes);
        Assert.Equal(3, replacedState.Attempts);
        MockRecordService.Verify(
            x => x.ReadAsync(FlowKey, null, It.IsAny<CancellationToken>()),
            Times.Exactly(2)
        );
    }

    [Fact]
    public async Task VerifyAsync_WhenTheFifthGuessIsWrong_EndsTheFlow()
    {
        var mockContext = CreateContext(mockSettings: null);
        SetupGet(Serialize(attempts: DefaultLocalAccountEmailCodes.MaxAttempts - 1));
        SetupReplace(version: 3, replaced: true);
        SetupRemove();

        using var code = Secret.Create("000000".AsSpan());
        var accountId = await EmailCodes.VerifyAsync(
            mockContext.Object,
            new EmailCodeFlow(Purpose, FlowId),
            code,
            CancellationToken.None
        );

        Assert.Null(accountId);
    }

    [Fact]
    public async Task VerifyAsync_ForAnUnknownFlow_ReturnsNull()
    {
        var mockContext = CreateContext(mockSettings: null);
        SetupGet(bytes: null);

        using var code = Secret.Create(Code.AsSpan());
        var accountId = await EmailCodes.VerifyAsync(
            mockContext.Object,
            new EmailCodeFlow(Purpose, FlowId),
            code,
            CancellationToken.None
        );

        Assert.Null(accountId);
    }

    [Fact]
    public async Task VerifyAsync_WhenTheStoredFlowLacksAMember_LogsItAndReturnsNull()
    {
        var mockContext = CreateContext(mockSettings: null);
        var node = Assert.IsType<JsonObject>(JsonNode.Parse(Serialize(attempts: 0)));
        node.Remove("email");
        SetupGet(JsonSerializer.SerializeToUtf8Bytes(node));

        using var code = Secret.Create(Code.AsSpan());
        var match = await EmailCodes.VerifyAsync(
            mockContext.Object,
            new EmailCodeFlow(Purpose, FlowId),
            code,
            CancellationToken.None
        );

        Assert.Null(match);
        AssertLogsTheUnreadRecord();
    }

    [Fact]
    public async Task VerifyAsync_WhenTheStoredFlowIsNull_LogsItAndReturnsNull()
    {
        var mockContext = CreateContext(mockSettings: null);
        SetupGet("null"u8.ToArray());

        using var code = Secret.Create(Code.AsSpan());
        var match = await EmailCodes.VerifyAsync(
            mockContext.Object,
            new EmailCodeFlow(Purpose, FlowId),
            code,
            CancellationToken.None
        );

        Assert.Null(match);
        AssertLogsTheUnreadRecord();
    }

    [Fact]
    public async Task VerifyAsync_WhenTheFlowHasExpiredByThisReplicasClock_RefusesWithoutCountingTheGuess()
    {
        var mockContext = CreateContext(mockSettings: null);
        SetupGet(Serialize(attempts: 2));
        TimeProvider.Advance(Lifetime);

        using var code = Secret.Create(Code.AsSpan());
        var match = await EmailCodes.VerifyAsync(
            mockContext.Object,
            new EmailCodeFlow(Purpose, FlowId),
            code,
            CancellationToken.None
        );

        Assert.Null(match);
        MockRecordService.Verify(
            x => x.ReadAsync(FlowKey, null, It.IsAny<CancellationToken>()),
            Times.Once
        );
    }

    #endregion

    #region ConsumeAsync Tests

    [Fact]
    public async Task ConsumeAsync_WhenTheFlowExists_TakesItAndReturnsTrue()
    {
        var mockContext = CreateContext(mockSettings: null);
        var serialized = Serialize(attempts: 0);
        var taken = Stored(serialized, revision: 3);
        MockRecordService
            .Setup(x => x.TakeAsync(FlowKey, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(taken)
            .Verifiable();

        var consumed = await EmailCodes.ConsumeAsync(
            mockContext.Object,
            new EmailCodeFlow(Purpose, FlowId),
            CancellationToken.None
        );

        Assert.True(consumed);
    }

    [Fact]
    public async Task ConsumeAsync_WhenTheFlowIsGone_ReturnsFalse()
    {
        var mockContext = CreateContext(mockSettings: null);
        MockRecordService
            .Setup(x => x.TakeAsync(FlowKey, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync((StoredRecord?)null)
            .Verifiable();

        var consumed = await EmailCodes.ConsumeAsync(
            mockContext.Object,
            new EmailCodeFlow(Purpose, FlowId),
            CancellationToken.None
        );

        Assert.False(consumed);
    }

    #endregion

    #region Across Nodes Tests

    private DefaultLocalAccountEmailCodes CreateNode()
    {
        var recordService = CoordinationServices.GetRequiredService<IRecordService>();
        var counterService = CoordinationServices.GetRequiredService<ICounterService>();
        var hostOptions = SingleNodeCoordination.CreateHostOptions();
        return new DefaultLocalAccountEmailCodes(
            recordService,
            counterService,
            hostOptions,
            MockMailSender.Object,
            MockCryptoService.Object,
            TimeProvider,
            Logger
        );
    }

    private Mock<IReadOnlySettingCollection> CreateSendSettings(int sendsPerHour)
    {
        var mockSettings = CreateSettings(sendsPerHour);
        mockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.EmailCodeLifetime))
            .Returns(Lifetime)
            .Verifiable();
        mockSettings
            .Setup(x => x.GetValue(InteractiveSettingKeys.BrandingDisplayName))
            .Returns(string.Empty)
            .Verifiable();
        return mockSettings;
    }

    [Fact]
    public void ForTenant_Always_MatchesTheTenantKeyspaces()
    {
        var hostOptions = SingleNodeCoordination.CreateHostOptions();
        var expected = new TenantKeyspaces(hostOptions).ForTenant(TenantId);
        Assert.Equal(expected, EmailCodes.ForTenant(TenantId));
    }

    [Fact]
    public async Task ConsumeAsync_OnTwoNodes_RedeemsTheCodeOnce()
    {
        var mockSettings = CreateSendSettings(sendsPerHour: 5);
        var mockContext = CreateContext(mockSettings);
        MockCryptoService
            .Setup(x => x.GenerateKey(32, BinaryTextFormat.Base64UrlStrict))
            .Returns(FlowId)
            .Verifiable();

        LocalAccountCodeMail? mail = null;
        MockMailSender
            .Setup(x =>
                x.SendAsync(It.IsAny<LocalAccountCodeMail>(), It.IsAny<CancellationToken>())
            )
            .Callback<LocalAccountCodeMail, CancellationToken>((sent, _) => mail = sent)
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var first = CreateNode();
        var second = CreateNode();
        var locale = LocalAccountMailComposerTests.CreateLocale();
        var account = Account();
        var sentFlowId = await first.SendAsync(
            mockContext.Object,
            Purpose,
            account,
            locale,
            CancellationToken.None
        );

        Assert.Equal(FlowId, sentFlowId);
        Assert.NotNull(mail);
        var digits = mail.Code.ToString("D6", CultureInfo.InvariantCulture);
        var digitSpan = digits.AsSpan();
        using var code = Secret.Create(digitSpan);
        var flow = new EmailCodeFlow(Purpose, FlowId);

        var match = await second.VerifyAsync(
            mockContext.Object,
            flow,
            code,
            CancellationToken.None
        );
        var firstTake = first.ConsumeAsync(mockContext.Object, flow, CancellationToken.None);
        var secondTake = second.ConsumeAsync(mockContext.Object, flow, CancellationToken.None);
        var firstTask = firstTake.AsTask();
        var secondTask = secondTake.AsTask();
        var consumed = await Task.WhenAll(firstTask, secondTask);
        var again = await first.VerifyAsync(mockContext.Object, flow, code, CancellationToken.None);

        Assert.NotNull(match);
        Assert.Single(consumed, taken => taken);
        Assert.Null(again);
    }

    [Fact]
    public async Task SendAsync_OnTwoNodes_SharesTheHourlyLimit()
    {
        var mockSettings = CreateSendSettings(sendsPerHour: 1);
        var mockContext = CreateContext(mockSettings);
        MockCryptoService
            .Setup(x => x.GenerateKey(32, BinaryTextFormat.Base64UrlStrict))
            .Returns(FlowId)
            .Verifiable();
        MockMailSender
            .Setup(x =>
                x.SendAsync(It.IsAny<LocalAccountCodeMail>(), It.IsAny<CancellationToken>())
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var first = CreateNode();
        var second = CreateNode();
        var locale = LocalAccountMailComposerTests.CreateLocale();
        var account = Account();

        var firstFlowId = await first.SendAsync(
            mockContext.Object,
            Purpose,
            account,
            locale,
            CancellationToken.None
        );
        var secondFlowId = await second.SendAsync(
            mockContext.Object,
            Purpose,
            account,
            locale,
            CancellationToken.None
        );

        Assert.Equal(FlowId, firstFlowId);
        Assert.Null(secondFlowId);
        MockMailSender.Verify(
            x => x.SendAsync(It.IsAny<LocalAccountCodeMail>(), It.IsAny<CancellationToken>()),
            Times.Once
        );
    }

    #endregion
}
