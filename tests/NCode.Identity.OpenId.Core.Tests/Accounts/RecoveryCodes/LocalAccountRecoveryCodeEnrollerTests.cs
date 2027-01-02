// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Buffers;
using NCode.Identity.Cryptography;
using NCode.Identity.Mail;
using NCode.Identity.OpenId.Accounts.Authentication.RecoveryCodes;
using NCode.Identity.OpenId.Accounts.Authentication.SecondFactorNotices;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Core.Tests.Accounts.Totp;
using NCode.Identity.OpenId.Locales;
using NCode.Identity.OpenId.Settings;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Accounts.RecoveryCodes;

public sealed class LocalAccountRecoveryCodeEnrollerTests : BaseSignedInAccountTests
{
    private const string CredentialId = "credential-new";

    private static InteractiveLocale Locale { get; } = LocalAccountMailComposerTests.CreateLocale();

    private Mock<ICryptoService> MockCryptoService { get; }
    private Mock<IMailSender> MockMailSender { get; }
    private Mock<IMailTransport> MockMailTransport { get; }
    private LocalAccountRecoveryCodeEnroller Enroller { get; }
    private InteractiveSecondFactorEnrollmentContext Context { get; }

    public LocalAccountRecoveryCodeEnrollerTests()
    {
        MockCryptoService = CreateStrictMock<ICryptoService>();
        MockMailSender = CreateStrictMock<IMailSender>();
        MockMailTransport = CreateStrictMock<IMailTransport>();

        // A test that mails replaces this default.
        MockMailTransport
            .SetupGet(x => x.IsConfigured)
            .Returns(false)
            .Verifiable(Times.Between(0, int.MaxValue, Moq.Range.Inclusive));
        Enroller = new LocalAccountRecoveryCodeEnroller(
            MockStoreManagerFactory.Object,
            AccountFinder,
            MockCryptoService.Object,
            TotpTestData.CreateSerializer(),
            MockAuditEventRecorder.Object,
            new LocalAccountSecondFactorNotifier(
                MockMailSender.Object,
                MockMailTransport.Object,
                CreateStrictMock<IUiLocaleCatalog>().Object,
                new FakeTimeProvider(TotpTestData.Now),
                new Microsoft.Extensions.Logging.Testing.FakeLogger<LocalAccountSecondFactorNotifier>()
            ),
            new FakeTimeProvider(TotpTestData.Now)
        );
        Context = new InteractiveSecondFactorEnrollmentContext
        {
            OpenIdContext = MockContext.Object,
            Connection = Connection,
            Principal = Principal,
            BindingId = "session-1",
            Locale = Locale,
        };
    }

    private void SetupEnabled(bool isEnabled = true) =>
        MockSettings
            .Setup(x => x.GetValue(OpenIdSettingKeys.RecoveryCodesEnabled))
            .Returns(isEnabled)
            .Verifiable();

    private static PersistedLocalAccountCredential CreateCredential(string kind, string id) =>
        new()
        {
            TenantId = TenantId,
            LocalAccountId = LocalAccountId,
            CredentialId = id,
            Kind = kind,
            Name = kind,
            CreatedWhen = TotpTestData.Now.AddDays(-1),
            Data = JsonElement.Parse("{}"),
            ConcurrencyToken = "token-1",
        };

    private List<PersistedLocalAccountCredential> SetupAdded(
        List<PersistedLocalAccountCredential> captured,
        List<PersistedLocalAccountCredential> held
    )
    {
        var removedCredentials = new List<PersistedLocalAccountCredential>();
        MockCredentialStore.SetupCredentials(() => held);
        MockCredentialStore
            .Setup(x =>
                x.RemoveAsync(
                    It.IsAny<PersistedLocalAccountCredential>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback(
                (PersistedLocalAccountCredential credential, CancellationToken _) =>
                    removedCredentials.Add(credential)
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.AtMostOnce());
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
                ) => captured.Add(credential)
            )
            .ReturnsAsync(true)
            .Verifiable();
        MockCryptoService
            .Setup(x => x.GenerateKey(16, BinaryTextFormat.Base64UrlStrict))
            .Returns(CredentialId)
            .Verifiable();
        SetupSaveChanges();
        MockAuditEventRecorder
            .Setup(x =>
                x.RecordSecondFactorEnrolledAsync(
                    MockContext.Object,
                    PrincipalId,
                    LocalAccountId,
                    "recovery_code",
                    CredentialId
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        return removedCredentials;
    }

    [Fact]
    public async Task BeginAsync_AccountWithAnAuthenticator_StoresTenHashesAndIssuesTheCodes()
    {
        SetupEnabled();
        SetupAccount(CreateAccount());
        var added = new List<PersistedLocalAccountCredential>();
        SetupAdded(added, [CreateCredential("totp", "credential-0")]);

        var result = await Enroller.BeginAsync(Context, CancellationToken.None);

        Assert.True(result.IsAccepted);
        Assert.Equal(CredentialId, result.CredentialId);
        using var issued = result.IssuedCodes;
        Assert.NotNull(issued);
        var codes = issued.Reveal().ToString().Split('\n');
        Assert.Equal(RecoveryCodeSets.CodeCount, codes.Length);
        var stored = Assert.Single(added);
        Assert.Equal("recovery_code", stored.Kind);
        Assert.Equal("RecoveryCodesName", stored.Name);
        Assert.Equal(RecoveryCodeSets.CodeCount, ReadHashes(stored).Count);
        var storedText = stored.Data.GetRawText();
        foreach (var code in codes)
        {
            var bare = code.Replace("-", string.Empty);
            Assert.DoesNotContain(code, storedText, StringComparison.Ordinal);
            Assert.DoesNotContain(bare, storedText, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task BeginAsync_Generated_MailsTheAccount()
    {
        SetupEnabled();
        SetupAccount(CreateAccount());
        SetupAdded([], [CreateCredential("totp", "credential-0")]);
        MockMailTransport.SetupGet(x => x.IsConfigured).Returns(true).Verifiable();
        SetupBranding("Acme");
        var expected = new LocalAccountNoticeMail(
            Email,
            "Acme",
            "RecoveryCodesMailSubject",
            "RecoveryCodesMailBody"
        );
        MockMailSender
            .Setup(x => x.SendAsync(expected, It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        var result = await Enroller.BeginAsync(Context, CancellationToken.None);

        Assert.True(result.IsAccepted);
        using var issued = result.IssuedCodes;
    }

    [Fact]
    public async Task BeginAsync_SetHeld_ReplacesItInOneSave()
    {
        SetupEnabled();
        SetupAccount(CreateAccount());
        var heldSet = CreateCredential("recovery_code", "credential-old");
        var added = new List<PersistedLocalAccountCredential>();
        var removed = SetupAdded(added, [CreateCredential("totp", "credential-0"), heldSet]);

        var result = await Enroller.BeginAsync(Context, CancellationToken.None);

        Assert.True(result.IsAccepted);
        using var issued = result.IssuedCodes;
        Assert.Same(heldSet, Assert.Single(removed));
        Assert.Single(added);
        MockStoreManager.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task BeginAsync_NoAuthenticator_IsRefusedAndStoresNothing()
    {
        SetupEnabled();
        SetupAccount(CreateAccount());
        MockCredentialStore.SetupCredentials(() =>
            [CreateCredential("recovery_code", "credential-old")]
        );

        var result = await Enroller.BeginAsync(Context, CancellationToken.None);

        Assert.False(result.IsAccepted);
        Assert.Equal(InteractiveSecondFactorErrors.Unavailable, result.Error);
        Assert.Null(result.IssuedCodes);
        MockStoreManager.Verify(
            x => x.SaveChangesAsync(It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    [Fact]
    public async Task CanEnrollAsync_NoAuthenticator_ReturnsFalse()
    {
        SetupEnabled();
        SetupAccount(CreateAccount());
        MockCredentialStore.SetupCredentials(() =>
            [CreateCredential("recovery_code", "credential-old")]
        );

        var result = await Enroller.CanEnrollAsync(Context, CancellationToken.None);

        Assert.False(result);
    }

    [Fact]
    public async Task CanEnrollAsync_AccountWithAnAuthenticator_ReturnsTrue()
    {
        SetupEnabled();
        SetupAccount(CreateAccount());
        MockCredentialStore.SetupCredentials(() => [CreateCredential("totp", "credential-0")]);

        var result = await Enroller.CanEnrollAsync(Context, CancellationToken.None);

        Assert.True(result);
    }

    [Fact]
    public async Task CanEnrollAsync_KindOff_ReturnsFalse()
    {
        SetupEnabled(isEnabled: false);
        SetupStoreManager();

        var result = await Enroller.CanEnrollAsync(Context, CancellationToken.None);

        Assert.False(result);
    }

    private static IReadOnlyList<string> ReadHashes(PersistedLocalAccountCredential set) =>
        TotpTestData
            .CreateSerializer()
            .Deserialize<RecoveryCodeData>(set.Data, RecoveryCodeJsonContext.Default.Options)
            .Hashes;
}
