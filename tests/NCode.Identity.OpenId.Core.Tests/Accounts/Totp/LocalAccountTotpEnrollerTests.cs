// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Buffers;
using NCode.Identity.Cryptography;
using NCode.Identity.Mail;
using NCode.Identity.OpenId.Accounts;
using NCode.Identity.OpenId.Accounts.Authentication;
using NCode.Identity.OpenId.Accounts.Authentication.Enrollments;
using NCode.Identity.OpenId.Accounts.Authentication.SecondFactorNotices;
using NCode.Identity.OpenId.Accounts.Authentication.Totp;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Locales;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Persistence.Stores;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Accounts.Totp;

public sealed class LocalAccountTotpEnrollerTests : BaseSignedInAccountTests
{
    private const string EnrollmentId = "enrollment-1";
    private const string CredentialId = "credential-new";

    private static InteractiveLocale Locale { get; } = LocalAccountMailComposerTests.CreateLocale();
    private static PendingEnrollmentOwner Owner { get; } = new("totp", LocalAccountId, "session-1");

    private Mock<IPendingEnrollments> MockPendingEnrollments { get; }
    private Mock<ICryptoService> MockCryptoService { get; }
    private Mock<IMailTransport> MockMailTransport { get; }
    private FakeLogger<LocalAccountTotpEnroller> Logger { get; } = new();
    private FakeLogger<LocalAccountSecondFactorNotifier> NoticeLogger { get; } = new();
    private LocalAccountTotpEnroller Enroller { get; }
    private InteractiveSecondFactorEnrollmentContext Context { get; }

    public LocalAccountTotpEnrollerTests()
    {
        MockPendingEnrollments = CreateStrictMock<IPendingEnrollments>();
        MockCryptoService = CreateStrictMock<ICryptoService>();
        MockMailTransport = CreateStrictMock<IMailTransport>();
        Enroller = CreateEnroller(AccountFinder);
        Context = new InteractiveSecondFactorEnrollmentContext
        {
            OpenIdContext = MockContext.Object,
            Connection = Connection,
            Principal = Principal,
            BindingId = "session-1",
            Locale = Locale,
        };
    }

    private LocalAccountTotpEnroller CreateEnroller(
        LocalAccountSignedInAccountFinder accountFinder
    ) =>
        new(
            MockStoreManagerFactory.Object,
            accountFinder,
            MockPendingEnrollments.Object,
            MockCryptoService.Object,
            TotpTestData.CreateSerializer(),
            new LocalAccountSecondFactorNotifier(
                CreateStrictMock<IMailSender>().Object,
                MockMailTransport.Object,
                CreateStrictMock<IUiLocaleCatalog>().Object,
                new FakeTimeProvider(TotpTestData.Now),
                NoticeLogger
            ),
            MockAuditEventRecorder.Object,
            new FakeTimeProvider(TotpTestData.Now),
            Logger
        );

    // The limit check and the notifier log every exception, a strict mock's refusal included, so a log entry that no
    // test read and cleared is a call the test doesn't expect.
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing)
            return;

        Assert.Empty(Logger.Collector.GetSnapshot());
        Assert.Empty(NoticeLogger.Collector.GetSnapshot());
    }

    private void AssertLogsTheFailedLimitCheck()
    {
        var record = Assert.Single(Logger.Collector.GetSnapshot());
        Assert.Equal(40002, record.Id.Id);
        Assert.Equal(LogLevel.Error, record.Level);
        Logger.Collector.Clear();
    }

    private void SetupEnabled(bool isEnabled = true) =>
        MockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.TotpEnabled))
            .Returns(isEnabled)
            .Verifiable();

    private void SetupHeld(int count, PersistedLocalAccount? account = null)
    {
        SetupEnabled();
        SetupAccount(account ?? CreateAccount());
        var held = CreateHeld(count)
            .Append(TotpTestData.CreateCredential("other", kind: "recovery_code"))
            .ToList();
        MockCredentialStore.SetupCredentials(() => held);
    }

    private void SetupCount(int? remaining) =>
        MockPendingEnrollments
            .Setup(x =>
                x.CountAttemptAsync(
                    MockContext.Object,
                    Owner,
                    EnrollmentId,
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(remaining)
            .Verifiable();

    private void SetupReveal(bool isRevealed = true) =>
        MockPendingEnrollments
            .Setup(x =>
                x.TryRevealAsync(
                    MockContext.Object,
                    Owner,
                    EnrollmentId,
                    It.IsAny<IBufferWriter<byte>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                (
                    OpenIdContext _,
                    PendingEnrollmentOwner _,
                    string _,
                    IBufferWriter<byte> destination,
                    CancellationToken _
                ) =>
                {
                    if (isRevealed)
                        destination.Write(TotpTestData.Secret);
                    return isRevealed;
                }
            )
            .Verifiable();

    private void SetupTake(bool isTaken) =>
        MockPendingEnrollments
            .Setup(x =>
                x.TakeAsync(MockContext.Object, Owner, EnrollmentId, It.IsAny<CancellationToken>())
            )
            .ReturnsAsync(isTaken)
            .Verifiable();

    // The identifier of a stored authenticator holds 128 random bits.
    private void SetupCredentialId() =>
        MockCryptoService
            .Setup(x => x.GenerateKey(16, BinaryTextFormat.Base64UrlStrict))
            .Returns(CredentialId)
            .Verifiable();

    private async ValueTask<InteractiveSecondFactorEnrollmentResult> ConfirmAsync(
        string code,
        string name,
        CancellationToken cancellationToken
    )
    {
        using var response = Secret.Create(code.AsSpan());
        return await Enroller.ConfirmAsync(
            Context,
            EnrollmentId,
            response,
            name,
            cancellationToken
        );
    }

    #region Kind Property Tests

    [Fact]
    public void Kind_Always_IsTotp()
    {
        Assert.Equal(SecondFactorKinds.Totp, Enroller.Kind);
    }

    #endregion

    #region RequiresScript Property Tests

    [Fact]
    public void RequiresScript_Always_IsFalse()
    {
        Assert.False(Enroller.RequiresScript);
    }

    #endregion

    #region MaxNameLength Property Tests

    [Fact]
    public void MaxNameLength_Always_IsTheLimitOfAStoredCredential()
    {
        Assert.Equal(AccountMaxLengths.CredentialName, Enroller.MaxNameLength);
    }

    #endregion

    #region GetDisplayName Tests

    [Fact]
    public void GetDisplayName_Locale_ReturnsItsWording()
    {
        var displayName = Enroller.GetDisplayName(Locale);

        Assert.Equal("AuthenticatorAppName", displayName);
    }

    #endregion

    #region CanEnrollAsync Tests

    [Theory]
    [InlineData(0, true)]
    [InlineData(4, true)]
    [InlineData(5, false)]
    public async Task CanEnrollAsync_Account_EnrollsUpToFive(int held, bool expected)
    {
        SetupHeld(held);

        Assert.Equal(expected, await Enroller.CanEnrollAsync(Context, CancellationToken.None));
    }

    [Fact]
    public async Task CanEnrollAsync_KindIsOff_ReturnsFalse()
    {
        SetupEnabled(isEnabled: false);
        SetupStoreManager();

        Assert.False(await Enroller.CanEnrollAsync(Context, CancellationToken.None));
    }

    [Fact]
    public async Task CanEnrollAsync_DisabledAccount_ReturnsFalse()
    {
        SetupEnabled();
        SetupAccount(CreateAccount(isEnabled: false));

        Assert.False(await Enroller.CanEnrollAsync(Context, CancellationToken.None));
    }

    [Fact]
    public async Task CanEnrollAsync_StoreWithoutCredentials_ReturnsFalse()
    {
        SetupEnabled();
        SetupAccount(CreateAccount());
        var enroller = CreateEnroller(
            CreateAccountFinder(LocalAccountStoreSetup.CreateCatalog(MockLocalAccountStore))
        );

        Assert.False(await enroller.CanEnrollAsync(Context, CancellationToken.None));
    }

    #endregion

    #region BeginAsync Tests

    [Fact]
    public async Task BeginAsync_Account_KeepsARandomSecretPending()
    {
        SetupHeld(0);
        var secrets = new List<byte[]>();
        MockPendingEnrollments
            .Setup(x =>
                x.CreateAsync(
                    MockContext.Object,
                    Owner,
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (
                    OpenIdContext _,
                    PendingEnrollmentOwner _,
                    ReadOnlyMemory<byte> secret,
                    CancellationToken _
                ) => secrets.Add(secret.ToArray())
            )
            .ReturnsAsync(EnrollmentId)
            .Verifiable();

        var first = await Enroller.BeginAsync(Context, CancellationToken.None);
        await Enroller.BeginAsync(Context, CancellationToken.None);

        Assert.Equal(EnrollmentId, first.EnrollmentId);
        Assert.Collection(
            secrets,
            secret => Assert.Equal(20, secret.Length),
            secret => Assert.Equal(20, secret.Length)
        );
        Assert.NotEqual(secrets[0], secrets[1]);
    }

    [Fact]
    public async Task BeginAsync_FiveAuthenticators_IsRefused()
    {
        SetupHeld(5);

        var result = await Enroller.BeginAsync(Context, CancellationToken.None);

        Assert.Equal(InteractiveSecondFactorErrors.TooManyCredentials, result.Error);
    }

    [Fact]
    public async Task BeginAsync_NoAccount_IsRefused()
    {
        SetupEnabled();
        SetupAccount(account: null);

        var result = await Enroller.BeginAsync(Context, CancellationToken.None);

        Assert.Equal(InteractiveSecondFactorErrors.Unavailable, result.Error);
    }

    #endregion

    #region GetSetupOrDefaultAsync Tests

    [Theory]
    [InlineData("Acme", UserName, Email, "otpauth://totp/Acme:user?")]
    [InlineData("", null, Email, "otpauth://totp/op.example:user%40example.com?")]
    [InlineData("Acme", null, null, "otpauth://totp/Acme:account-1?")]
    public async Task GetSetupOrDefaultAsync_PendingEnrollment_NamesTheTenantAndTheAccount(
        string displayName,
        string? userName,
        string? email,
        string expectedStart
    )
    {
        SetupEnabled();
        SetupAccount(CreateAccount(email: email, userName: userName));
        SetupReveal();
        SetupBranding(displayName);
        if (displayName.Length == 0)
            MockTenant.SetupGet(x => x.Issuer).Returns("https://op.example/acme").Verifiable();

        using var setup = await Enroller.GetSetupOrDefaultAsync(
            Context,
            EnrollmentId,
            CancellationToken.None
        );

        Assert.NotNull(setup);
        var setupUri = setup.SetupUri;
        Assert.NotNull(setupUri);
        Assert.StartsWith(expectedStart, setupUri.Reveal().ToString());
    }

    [Fact]
    public async Task GetSetupOrDefaultAsync_EnrollmentEnded_ReturnsNull()
    {
        SetupEnabled();
        SetupAccount(CreateAccount());
        SetupReveal(isRevealed: false);

        Assert.Null(
            await Enroller.GetSetupOrDefaultAsync(Context, EnrollmentId, CancellationToken.None)
        );
    }

    [Fact]
    public async Task GetSetupOrDefaultAsync_NoAccount_ReturnsNull()
    {
        SetupEnabled();
        SetupAccount(account: null);

        Assert.Null(
            await Enroller.GetSetupOrDefaultAsync(Context, EnrollmentId, CancellationToken.None)
        );
    }

    #endregion

    #region ConfirmAsync Tests

    [Fact]
    public async Task ConfirmAsync_RightCode_StoresAuditsAndMailsTheAuthenticator()
    {
        SetupEnabled();
        SetupAccount(CreateAccount());
        SetupCount(remaining: 4);
        SetupReveal();
        SetupTake(isTaken: true);
        SetupCredentialId();
        PersistedLocalAccountCredential? stored = null;
        byte[]? storedSecret = null;
        var held = TotpTestData.CreateCredential("credential-0");
        MockCredentialStore.SetupCredentials(() => stored is null ? [held] : [held, stored]);
        MockCredentialStore
            .Setup(x =>
                x.AddAsync(
                    It.IsAny<PersistedLocalAccountCredential>(),
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (
                    PersistedLocalAccountCredential credential,
                    ReadOnlyMemory<byte> secret,
                    CancellationToken _
                ) => (stored, storedSecret) = (credential, secret.ToArray())
            )
            .ReturnsAsync(true)
            .Verifiable();
        SetupSaveChanges();
        string? auditedId = null;
        MockAuditEventRecorder
            .Setup(x =>
                x.RecordSecondFactorEnrolledAsync(
                    MockContext.Object,
                    PrincipalId,
                    LocalAccountId,
                    SecondFactorKinds.Totp,
                    It.IsAny<string>()
                )
            )
            .Callback(
                (OpenIdContext _, string _, string _, string _, string credentialId) =>
                    auditedId = credentialId
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        MockMailTransport.SetupGet(x => x.IsConfigured).Returns(false).Verifiable();

        var result = await ConfirmAsync(
            TotpTestData.GetCode(TotpTestData.CurrentStep),
            "  My phone ",
            CancellationToken.None
        );

        Assert.True(result.IsAccepted);
        Assert.NotNull(stored);
        Assert.Equal(CredentialId, stored.CredentialId);
        Assert.Equal(CredentialId, result.CredentialId);
        Assert.Equal(CredentialId, auditedId);
        Assert.Equal(TenantId, stored.TenantId);
        Assert.Equal(LocalAccountId, stored.LocalAccountId);
        Assert.Equal(SecondFactorKinds.Totp, stored.Kind);
        Assert.Equal("My phone", stored.Name);
        Assert.Equal(TotpTestData.Now, stored.CreatedWhen);
        Assert.Equal(TotpTestData.CurrentStep, TotpTestData.ReadLastAcceptedStep(stored));
        Assert.Equal(TotpTestData.Secret, storedSecret);
    }

    [Theory]
    [InlineData(1, InteractiveSecondFactorErrors.InvalidCode)]
    [InlineData(0, InteractiveSecondFactorErrors.EnrollmentEnded)]
    public async Task ConfirmAsync_WrongCode_StoresNothingAndEndsAtTheLastAttempt(
        int remaining,
        string expectedError
    )
    {
        SetupEnabled();
        SetupAccount(CreateAccount());
        SetupCount(remaining);
        SetupReveal();
        if (remaining == 0)
            SetupTake(isTaken: true);

        var result = await ConfirmAsync("not a code", "Phone", CancellationToken.None);

        Assert.Equal(expectedError, result.Error);
    }

    [Fact]
    public async Task ConfirmAsync_CodeOutsideTheWindow_IsRefused()
    {
        SetupEnabled();
        SetupAccount(CreateAccount());
        SetupCount(remaining: 4);
        SetupReveal();

        var result = await ConfirmAsync(
            TotpTestData.GetCode(TotpTestData.CurrentStep - 2),
            "Phone",
            CancellationToken.None
        );

        Assert.Equal(InteractiveSecondFactorErrors.InvalidCode, result.Error);
    }

    [Fact]
    public async Task ConfirmAsync_EnrollmentEnded_IsRefused()
    {
        SetupEnabled();
        SetupAccount(CreateAccount());
        SetupCount(remaining: null);

        var result = await ConfirmAsync("123456", "Phone", CancellationToken.None);

        Assert.Equal(InteractiveSecondFactorErrors.EnrollmentEnded, result.Error);
    }

    [Fact]
    public async Task ConfirmAsync_SecretThatCannotBeRead_IsRefused()
    {
        SetupEnabled();
        SetupAccount(CreateAccount());
        SetupCount(remaining: 4);
        SetupReveal(isRevealed: false);

        var result = await ConfirmAsync("123456", "Phone", CancellationToken.None);

        Assert.Equal(InteractiveSecondFactorErrors.EnrollmentEnded, result.Error);
    }

    [Fact]
    public async Task ConfirmAsync_AnotherRequestConfirmedItFirst_IsRefused()
    {
        SetupHeld(0);
        SetupCount(remaining: 4);
        SetupReveal();
        SetupCredentialId();
        SetupTake(isTaken: false);

        var result = await ConfirmAsync(
            TotpTestData.GetCode(TotpTestData.CurrentStep),
            "Phone",
            CancellationToken.None
        );

        Assert.Equal(InteractiveSecondFactorErrors.EnrollmentEnded, result.Error);
    }

    [Fact]
    public async Task ConfirmAsync_TheClientDisconnectsAsTheEnrollmentIsTaken_StoresTheAuthenticator()
    {
        SetupEnabled();
        SetupAccount(CreateAccount());
        SetupCount(remaining: 4);
        SetupReveal();
        SetupCredentialId();
        using var requestSource = new CancellationTokenSource();
        MockPendingEnrollments
            .Setup(x =>
                x.TakeAsync(
                    MockContext.Object,
                    Owner,
                    EnrollmentId,
                    It.Is<CancellationToken>(token => token.CanBeCanceled)
                )
            )
            .Callback(requestSource.Cancel)
            .ReturnsAsync(true)
            .Verifiable();
        PersistedLocalAccountCredential? stored = null;
        MockCredentialStore.SetupCredentials(() => stored is null ? [] : [stored]);
        MockCredentialStore
            .Setup(x =>
                x.AddAsync(
                    It.IsAny<PersistedLocalAccountCredential>(),
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.Is<CancellationToken>(token =>
                        token.CanBeCanceled && !token.IsCancellationRequested
                    )
                )
            )
            .Callback(
                (
                    PersistedLocalAccountCredential credential,
                    ReadOnlyMemory<byte> _,
                    CancellationToken _
                ) => stored = credential
            )
            .ReturnsAsync(true)
            .Verifiable();
        MockStoreManager
            .Setup(x =>
                x.SaveChangesAsync(
                    It.Is<CancellationToken>(token =>
                        token.CanBeCanceled && !token.IsCancellationRequested
                    )
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        SetupEnrolledRecorded();
        MockMailTransport.SetupGet(x => x.IsConfigured).Returns(false).Verifiable();
        var code = TotpTestData.GetCode(TotpTestData.CurrentStep);

        var result = await ConfirmAsync(code, "Phone", requestSource.Token);

        Assert.True(requestSource.IsCancellationRequested);
        Assert.Equal(CredentialId, result.CredentialId);
    }

    [Fact]
    public async Task ConfirmAsync_FiveAuthenticators_IsRefused()
    {
        SetupHeld(5);
        SetupCount(remaining: 4);
        SetupReveal();

        var result = await ConfirmAsync(
            TotpTestData.GetCode(TotpTestData.CurrentStep),
            "Phone",
            CancellationToken.None
        );

        Assert.Equal(InteractiveSecondFactorErrors.TooManyCredentials, result.Error);
    }

    // Confirms an enrollment beside another confirmation that stores an authenticator at once. The store lists what it
    // is given by its creation moment and then its identifier, as it does in a database.
    private async ValueTask<InteractiveSecondFactorEnrollmentResult> ConfirmBesideAnotherAsync(
        Func<PersistedLocalAccountCredential, IReadOnlyList<PersistedLocalAccountCredential>> read,
        CancellationToken cancellationToken
    )
    {
        SetupEnabled();
        SetupAccount(CreateAccount());
        SetupCount(remaining: 4);
        SetupReveal();
        SetupTake(isTaken: true);
        SetupCredentialId();
        PersistedLocalAccountCredential? added = null;
        MockCredentialStore.SetupCredentials(() =>
            added is null
                ? CreateHeld(4)
                : read(added)
                    .OrderBy(credential => credential.CreatedWhen)
                    .ThenBy(credential => credential.CredentialId, StringComparer.Ordinal)
                    .ToList()
        );
        MockCredentialStore
            .Setup(x =>
                x.AddAsync(
                    It.IsAny<PersistedLocalAccountCredential>(),
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (
                    PersistedLocalAccountCredential credential,
                    ReadOnlyMemory<byte> _,
                    CancellationToken _
                ) => added = credential
            )
            .ReturnsAsync(true)
            .Verifiable();
        return await ConfirmAsync(
            TotpTestData.GetCode(TotpTestData.CurrentStep),
            "Phone",
            cancellationToken
        );
    }

    private static List<PersistedLocalAccountCredential> CreateHeld(int count) =>
        Enumerable
            .Range(0, count)
            .Select(index => TotpTestData.CreateCredential($"credential-{index}"))
            .ToList();

    private void SetupRemove(string credentialId, Times times) =>
        MockCredentialStore
            .Setup(x =>
                x.RemoveAsync(
                    It.Is<PersistedLocalAccountCredential>(credential =>
                        credential.CredentialId == credentialId
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable(times);

    private void SetupEnrolledRecorded() =>
        MockAuditEventRecorder
            .Setup(x =>
                x.RecordSecondFactorEnrolledAsync(
                    MockContext.Object,
                    PrincipalId,
                    LocalAccountId,
                    SecondFactorKinds.Totp,
                    CredentialId
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

    // The identifiers sort around the confirmation's own, which decides between two created at the same moment.
    [Theory]
    [InlineData("credential-another", 0)]
    [InlineData("credential-other", -1)]
    public async Task ConfirmAsync_AnotherStoredBeforeItsOwn_RemovesItsOwn(
        string otherId,
        int otherOffsetSeconds
    )
    {
        var otherCreatedWhen = TotpTestData.Now.AddSeconds(otherOffsetSeconds);
        var other = TotpTestData.CreateCredential(otherId, createdWhen: otherCreatedWhen);
        SetupRemove(CredentialId, Times.Once());
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Exactly(2));

        var result = await ConfirmBesideAnotherAsync(
            added => [.. CreateHeld(4), other, added],
            CancellationToken.None
        );

        Assert.Equal(InteractiveSecondFactorErrors.TooManyCredentials, result.Error);
    }

    [Theory]
    [InlineData("credential-other", 0)]
    [InlineData("credential-another", 1)]
    public async Task ConfirmAsync_AnotherStoredAfterItsOwn_RemovesAndAuditsTheOther(
        string otherId,
        int otherOffsetSeconds
    )
    {
        var otherCreatedWhen = TotpTestData.Now.AddSeconds(otherOffsetSeconds);
        var other = TotpTestData.CreateCredential(otherId, createdWhen: otherCreatedWhen);
        SetupRemove(otherId, Times.Once());
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Exactly(2));
        MockAuditEventRecorder
            .Setup(x =>
                x.RecordSecondFactorRemovedAsync(
                    MockContext.Object,
                    PrincipalId,
                    LocalAccountId,
                    SecondFactorKinds.Totp,
                    otherId
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        SetupEnrolledRecorded();
        MockMailTransport.SetupGet(x => x.IsConfigured).Returns(false).Verifiable(Times.Exactly(2));

        var result = await ConfirmBesideAnotherAsync(
            added => [.. CreateHeld(4), other, added],
            CancellationToken.None
        );

        Assert.Equal(CredentialId, result.CredentialId);
    }

    [Fact]
    public async Task ConfirmAsync_AnotherConfirmationRemovedItsOwnFirst_IsRefused()
    {
        SetupSaveChanges();

        var result = await ConfirmBesideAnotherAsync(_ => CreateHeld(5), CancellationToken.None);

        Assert.Equal(InteractiveSecondFactorErrors.TooManyCredentials, result.Error);
    }

    [Fact]
    public async Task ConfirmAsync_TheRemovalLosesItsRace_ReadsTheAuthenticatorsAgain()
    {
        var other = TotpTestData.CreateCredential(
            "credential-other",
            createdWhen: TotpTestData.Now
        );
        SetupRemove("credential-other", Times.Once());
        var saves = 0;
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(() =>
                ++saves == 2
                    ? ValueTask.FromException(new StoreConcurrencyException())
                    : ValueTask.CompletedTask
            )
            .Verifiable(Times.Exactly(2));
        SetupEnrolledRecorded();
        MockMailTransport.SetupGet(x => x.IsConfigured).Returns(false).Verifiable();

        // The other confirmation removes its own authenticator between the two reads.
        var reads = 0;
        var result = await ConfirmBesideAnotherAsync(
            added => ++reads == 1 ? [.. CreateHeld(4), other, added] : [.. CreateHeld(4), added],
            CancellationToken.None
        );

        Assert.Equal(CredentialId, result.CredentialId);
    }

    [Fact]
    public async Task ConfirmAsync_EachRemovalLosesItsRace_KeepsAndAuditsTheAuthenticator()
    {
        var other = TotpTestData.CreateCredential(
            "credential-other",
            createdWhen: TotpTestData.Now
        );
        SetupRemove("credential-other", Times.Exactly(3));
        var saves = 0;
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(() =>
                ++saves == 1
                    ? ValueTask.CompletedTask
                    : ValueTask.FromException(new StoreConcurrencyException())
            )
            .Verifiable(Times.Exactly(4));
        SetupEnrolledRecorded();
        MockMailTransport.SetupGet(x => x.IsConfigured).Returns(false).Verifiable();

        var result = await ConfirmBesideAnotherAsync(
            added => [.. CreateHeld(4), other, added],
            CancellationToken.None
        );

        Assert.Equal(CredentialId, result.CredentialId);
        AssertLogsTheFailedLimitCheck();
    }

    [Fact]
    public async Task ConfirmAsync_TheLimitCannotBeReadAfterTheSave_KeepsAndAuditsTheAuthenticator()
    {
        SetupEnabled();
        SetupAccount(CreateAccount());
        SetupCount(remaining: 4);
        SetupReveal();
        SetupTake(isTaken: true);
        SetupCredentialId();
        PersistedLocalAccountCredential? added = null;
        MockCredentialStore.SetupCredentials(() =>
            added is null ? [] : throw new InvalidOperationException("The store is down.")
        );
        MockCredentialStore
            .Setup(x =>
                x.AddAsync(
                    It.IsAny<PersistedLocalAccountCredential>(),
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (
                    PersistedLocalAccountCredential credential,
                    ReadOnlyMemory<byte> _,
                    CancellationToken _
                ) => added = credential
            )
            .ReturnsAsync(true)
            .Verifiable();
        SetupSaveChanges();
        MockAuditEventRecorder
            .Setup(x =>
                x.RecordSecondFactorEnrolledAsync(
                    MockContext.Object,
                    PrincipalId,
                    LocalAccountId,
                    SecondFactorKinds.Totp,
                    It.IsAny<string>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        MockMailTransport.SetupGet(x => x.IsConfigured).Returns(false).Verifiable();

        var result = await ConfirmAsync(
            TotpTestData.GetCode(TotpTestData.CurrentStep),
            "Phone",
            CancellationToken.None
        );

        Assert.True(result.IsAccepted);
        AssertLogsTheFailedLimitCheck();
    }

    [Fact]
    public async Task ConfirmAsync_TheAccountIsGoneAfterTheSave_KeepsAndAuditsTheAuthenticator()
    {
        var isSaved = false;
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Callback(() =>
            {
                isSaved = true;
                SetupAccount(account: null);
            })
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Once());
        SetupEnrolledRecorded();
        MockMailTransport.SetupGet(x => x.IsConfigured).Returns(false).Verifiable();

        var result = await ConfirmBesideAnotherAsync(
            _ => throw new InvalidOperationException("The credentials of no account are read."),
            CancellationToken.None
        );

        Assert.True(isSaved);
        Assert.Equal(CredentialId, result.CredentialId);
    }

    [Fact]
    public async Task ConfirmAsync_NoAccount_IsRefused()
    {
        SetupEnabled();
        SetupAccount(account: null);

        var result = await ConfirmAsync("123456", "Phone", CancellationToken.None);

        Assert.Equal(InteractiveSecondFactorErrors.Unavailable, result.Error);
    }

    [Theory]
    [InlineData("  ")]
    [InlineData("line\nbreak")]
    public async Task ConfirmAsync_InvalidName_CostsNoAttempt(string name)
    {
        var result = await ConfirmAsync("123456", name, CancellationToken.None);

        Assert.Equal(InteractiveSecondFactorErrors.InvalidName, result.Error);
    }

    [Fact]
    public async Task ConfirmAsync_NameOfSixtyFiveCharacters_CostsNoAttempt()
    {
        var name = new string('n', 65);

        var result = await ConfirmAsync("123456", name, CancellationToken.None);

        Assert.Equal(InteractiveSecondFactorErrors.InvalidName, result.Error);
    }

    [Fact]
    public async Task ConfirmAsync_NameOfSixtyFourCharacters_JudgesTheCode()
    {
        SetupEnabled();
        SetupAccount(CreateAccount());
        SetupCount(remaining: 4);
        SetupReveal();
        var name = new string('n', 64);

        var result = await ConfirmAsync("not a code", name, CancellationToken.None);

        Assert.Equal(InteractiveSecondFactorErrors.InvalidCode, result.Error);
    }

    #endregion
}
