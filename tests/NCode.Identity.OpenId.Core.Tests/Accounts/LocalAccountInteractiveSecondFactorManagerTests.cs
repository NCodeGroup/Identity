// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Identity.Mail;
using NCode.Identity.OpenId.Accounts.Authentication;
using NCode.Identity.OpenId.Accounts.Authentication.Passkeys;
using NCode.Identity.OpenId.Accounts.Authentication.RecoveryCodes;
using NCode.Identity.OpenId.Accounts.Authentication.SecondFactorNotices;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Core.Tests.Accounts.Totp;
using NCode.Identity.OpenId.Locales;
using NCode.Identity.Persistence.Stores;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Accounts;

public sealed class LocalAccountInteractiveSecondFactorManagerTests : BaseSignedInAccountTests
{
    private static InteractiveLocale Locale { get; } = LocalAccountMailComposerTests.CreateLocale();

    private Mock<IMailSender> MockMailSender { get; }
    private Mock<IMailTransport> MockMailTransport { get; }
    private Mock<IInteractiveSecondFactorEnroller> MockEnroller { get; }
    private FakeLogger<LocalAccountSecondFactorNotifier> NoticeLogger { get; } = new();
    private LocalAccountInteractiveSecondFactorManager Manager { get; }

    public LocalAccountInteractiveSecondFactorManagerTests()
    {
        MockMailSender = CreateStrictMock<IMailSender>();
        MockMailTransport = CreateStrictMock<IMailTransport>();
        MockEnroller = CreateStrictMock<IInteractiveSecondFactorEnroller>();
        Manager = CreateManager(AccountFinder);
    }

    // The notifier logs every exception of a notice, a strict mock's refusal included, so a log entry that no test read
    // and cleared is a notice the test doesn't expect.
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing)
            return;

        Assert.Empty(NoticeLogger.Collector.GetSnapshot());
    }

    private LocalAccountInteractiveSecondFactorManager CreateManager(
        LocalAccountSignedInAccountFinder accountFinder
    ) =>
        new(
            MockStoreManagerFactory.Object,
            accountFinder,
            [MockEnroller.Object],
            new LocalAccountSecondFactorNotifier(
                MockMailSender.Object,
                MockMailTransport.Object,
                CreateStrictMock<IUiLocaleCatalog>().Object,
                new FakeTimeProvider(TotpTestData.Now),
                NoticeLogger
            ),
            MockAuditEventRecorder.Object,
            TotpTestData.CreateSerializer()
        );

    private ValueTask<bool> RemoveAsync(string credentialId, CancellationToken cancellationToken) =>
        Manager.RemoveAsync(MockContext.Object, Principal, credentialId, Locale, cancellationToken);

    private void SetupRemove(PersistedLocalAccountCredential credential) =>
        MockCredentialStore
            .Setup(x => x.RemoveAsync(credential, It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

    private void SetupRemovalRecorded(string kind) =>
        MockAuditEventRecorder
            .Setup(x =>
                x.RecordSecondFactorRemovedAsync(
                    MockContext.Object,
                    PrincipalId,
                    LocalAccountId,
                    kind,
                    "credential-1"
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

    private void SetupNotice(string expectedBody)
    {
        MockMailTransport.SetupGet(x => x.IsConfigured).Returns(true).Verifiable();
        SetupBranding(string.Empty);
        var expected = new LocalAccountNoticeMail(Email, null, "Removed subject", expectedBody);
        MockMailSender
            .Setup(x => x.SendAsync(expected, It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
    }

    private void SetupEnrollerName()
    {
        MockEnroller.SetupGet(x => x.Kind).Returns("totp").Verifiable();
        MockEnroller.Setup(x => x.GetDisplayName(Locale)).Returns("Authenticator app").Verifiable();
    }

    #region CanHoldAsync Tests

    // The credential store is a strict mock without a setup, so a read of the credentials fails the test.
    [Fact]
    public async Task CanHoldAsync_Account_ReturnsTrueWithoutReadingItsCredentials()
    {
        SetupAccount(CreateAccount());

        Assert.True(
            await Manager.CanHoldAsync(MockContext.Object, Principal, CancellationToken.None)
        );
    }

    [Fact]
    public async Task ListOrDefaultAsync_PasskeyOfAnotherHost_IsRegisteredElsewhere()
    {
        SetupAccount(CreateAccount());
        MockTenant.SetupGet(x => x.Issuer).Returns("https://op.example/acme").Verifiable();
        SetupBranding("Acme");
        var here = CreatePasskey("credential-1", "op.example");
        var elsewhere = CreatePasskey("credential-2", "other.example");
        MockCredentialStore.SetupCredentials(() => [here, elsewhere]);

        var credentials = await Manager.ListOrDefaultAsync(
            MockContext.Object,
            Principal,
            CancellationToken.None
        );

        Assert.NotNull(credentials);
        Assert.Collection(
            credentials,
            credential => Assert.False(credential.IsRegisteredElsewhere),
            credential => Assert.True(credential.IsRegisteredElsewhere)
        );
    }

    [Fact]
    public async Task ListOrDefaultAsync_RecoveryCodes_CountsTheCodesLeft()
    {
        SetupAccount(CreateAccount());
        var codes = TotpTestData.CreateCredential(
            "credential-1",
            kind: SecondFactorKinds.RecoveryCode
        );
        codes.Data = TotpTestData
            .CreateSerializer()
            .Serialize(
                new RecoveryCodeData(["hash-1", "hash-2", "hash-3"]),
                RecoveryCodeJsonContext.Default.Options
            );
        var totp = TotpTestData.CreateCredential("credential-2");
        MockCredentialStore.SetupCredentials(() => [codes, totp]);

        var credentials = await Manager.ListOrDefaultAsync(
            MockContext.Object,
            Principal,
            CancellationToken.None
        );

        Assert.NotNull(credentials);
        Assert.Collection(
            credentials,
            credential => Assert.Equal(3, credential.RemainingCodes),
            credential => Assert.Null(credential.RemainingCodes)
        );
    }

    private static PersistedLocalAccountCredential CreatePasskey(
        string credentialId,
        string relyingPartyId
    )
    {
        var data = new PasskeyCredentialData
        {
            CredentialId = "AQID",
            PublicKey = "AQID",
            RelyingPartyId = relyingPartyId,
            SignCount = 0,
            Transports = ["internal"],
            IsUserVerified = true,
            IsBackupEligible = false,
            IsBackedUp = false,
            Aaguid = Guid.Empty,
        };
        var credential = TotpTestData.CreateCredential(credentialId, kind: "passkey");
        credential.Data = TotpTestData
            .CreateSerializer()
            .Serialize(data, PasskeyJsonContext.Default.Options);
        return credential;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CanHoldAsync_NoUsableAccount_ReturnsFalse(bool isDisabled)
    {
        SetupAccount(isDisabled ? CreateAccount(isEnabled: false) : null);

        Assert.False(
            await Manager.CanHoldAsync(MockContext.Object, Principal, CancellationToken.None)
        );
    }

    [Fact]
    public async Task CanHoldAsync_StoreWithoutCredentials_ReturnsFalse()
    {
        SetupAccount(CreateAccount());
        var manager = CreateManager(
            CreateAccountFinder(LocalAccountStoreSetup.CreateCatalog(MockLocalAccountStore))
        );

        Assert.False(
            await manager.CanHoldAsync(MockContext.Object, Principal, CancellationToken.None)
        );
    }

    #endregion

    #region ListOrDefaultAsync Tests

    [Fact]
    public async Task ListOrDefaultAsync_Account_ListsItsCredentialsInOrder()
    {
        SetupAccount(CreateAccount());
        var used = TotpTestData.CreateCredential("credential-1", failureCount: 99);
        used.LastUsedWhen = TotpTestData.Now;
        var suspended = TotpTestData.CreateCredential("credential-2", failureCount: 100);
        MockCredentialStore.SetupCredentials(() => [used, suspended]);

        var credentials = await Manager.ListOrDefaultAsync(
            MockContext.Object,
            Principal,
            CancellationToken.None
        );

        Assert.NotNull(credentials);
        Assert.Collection(
            credentials,
            credential =>
            {
                Assert.Equal("credential-1", credential.CredentialId);
                Assert.Equal("totp", credential.Kind);
                Assert.Equal("Phone", credential.Name);
                Assert.Equal(used.CreatedWhen, credential.CreatedWhen);
                Assert.Equal(TotpTestData.Now, credential.LastUsedWhen);
                Assert.False(credential.IsSuspended);
            },
            credential =>
            {
                Assert.Equal("credential-2", credential.CredentialId);
                Assert.Null(credential.LastUsedWhen);
                Assert.True(credential.IsSuspended);
            }
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ListOrDefaultAsync_NoUsableAccount_ReturnsNull(bool isDisabled)
    {
        SetupAccount(isDisabled ? CreateAccount(isEnabled: false) : null);

        Assert.Null(
            await Manager.ListOrDefaultAsync(MockContext.Object, Principal, CancellationToken.None)
        );
    }

    [Fact]
    public async Task ListOrDefaultAsync_StoreWithoutCredentials_ReturnsNull()
    {
        SetupAccount(CreateAccount());
        var manager = CreateManager(
            CreateAccountFinder(LocalAccountStoreSetup.CreateCatalog(MockLocalAccountStore))
        );

        Assert.Null(
            await manager.ListOrDefaultAsync(MockContext.Object, Principal, CancellationToken.None)
        );
    }

    #endregion

    #region RenameAsync Tests

    [Fact]
    public async Task RenameAsync_OwnCredential_SavesTheNameAndAudits()
    {
        SetupAccount(CreateAccount());
        var credential = TotpTestData.CreateCredential();
        MockCredentialStore.SetupCredentials(() => [credential]);
        MockCredentialStore
            .Setup(x => x.UpdateAsync(credential, It.IsAny<CancellationToken>()))
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        SetupSaveChanges();
        MockAuditEventRecorder
            .Setup(x =>
                x.RecordSecondFactorRenamedAsync(
                    MockContext.Object,
                    PrincipalId,
                    LocalAccountId,
                    "totp",
                    "credential-1"
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

        Assert.True(
            await Manager.RenameAsync(
                MockContext.Object,
                Principal,
                "credential-1",
                "Work phone",
                CancellationToken.None
            )
        );
        Assert.Equal("Work phone", credential.Name);
    }

    [Fact]
    public async Task RenameAsync_UnknownCredential_ReturnsFalseAndAuditsNothing()
    {
        SetupAccount(CreateAccount());
        MockCredentialStore.SetupCredentials(() => []);

        Assert.False(
            await Manager.RenameAsync(
                MockContext.Object,
                Principal,
                "credential-1",
                "Work phone",
                CancellationToken.None
            )
        );
    }

    #endregion

    #region RemoveAsync Tests

    [Fact]
    public async Task RemoveAsync_HeldCredential_RemovesAuditsAndMailsIt()
    {
        SetupAccount(CreateAccount());
        var credential = TotpTestData.CreateCredential();
        MockCredentialStore.SetupCredentials(() => [credential]);
        SetupRemove(credential);
        SetupSaveChanges();
        SetupRemovalRecorded("totp");
        SetupEnrollerName();
        SetupNotice("Removed Authenticator app");

        Assert.True(await RemoveAsync("credential-1", CancellationToken.None));
    }

    [Fact]
    public async Task RemoveAsync_LastAuthenticator_RemovesTheRecoveryCodes()
    {
        SetupAccount(CreateAccount());
        var credential = TotpTestData.CreateCredential();
        var codes = TotpTestData.CreateCredential("credential-2", kind: "recovery_code");
        MockCredentialStore.SetupCredentials(() => [credential, codes]);
        SetupRemove(credential);
        SetupRemove(codes);
        SetupSaveChanges();
        SetupRemovalRecorded("totp");
        MockAuditEventRecorder
            .Setup(x =>
                x.RecordSecondFactorRemovedAsync(
                    MockContext.Object,
                    PrincipalId,
                    LocalAccountId,
                    "recovery_code",
                    "credential-2"
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        SetupEnrollerName();
        SetupNotice("Removed Authenticator app");

        Assert.True(await RemoveAsync("credential-1", CancellationToken.None));

        MockCredentialStore.Verify(
            x => x.RemoveAsync(codes, It.IsAny<CancellationToken>()),
            Times.Once
        );
    }

    [Fact]
    public async Task RemoveAsync_OtherAuthenticatorLeft_KeepsTheRecoveryCodes()
    {
        SetupAccount(CreateAccount());
        var credential = TotpTestData.CreateCredential();
        var other = TotpTestData.CreateCredential("credential-2");
        var codes = TotpTestData.CreateCredential("credential-3", kind: "recovery_code");
        MockCredentialStore.SetupCredentials(() => [credential, other, codes]);
        SetupRemove(credential);
        SetupSaveChanges();
        SetupRemovalRecorded("totp");
        SetupEnrollerName();
        SetupNotice("Removed Authenticator app");

        Assert.True(await RemoveAsync("credential-1", CancellationToken.None));

        MockCredentialStore.Verify(
            x => x.RemoveAsync(codes, It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    [Fact]
    public async Task RemoveAsync_KindWithoutAnEnroller_NamesTheKindItself()
    {
        SetupAccount(CreateAccount());
        var credential = TotpTestData.CreateCredential(kind: "hardware_token");
        MockCredentialStore.SetupCredentials(() => [credential]);
        SetupRemove(credential);
        SetupSaveChanges();
        SetupRemovalRecorded("hardware_token");
        MockEnroller.SetupGet(x => x.Kind).Returns("totp").Verifiable();
        SetupNotice("Removed hardware_token");

        Assert.True(await RemoveAsync("credential-1", CancellationToken.None));
    }

    [Fact]
    public async Task RemoveAsync_CredentialUsedMeanwhile_RemovesItAsItIsNow()
    {
        SetupAccount(CreateAccount());
        var stale = TotpTestData.CreateCredential();
        var current = TotpTestData.CreateCredential();
        var reads = 0;
        MockCredentialStore.SetupCredentials(() => [++reads == 1 ? stale : current]);
        SetupRemove(stale);
        SetupRemove(current);
        var saves = 0;
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Returns(() =>
                ++saves == 1
                    ? ValueTask.FromException(new StoreConcurrencyException())
                    : ValueTask.CompletedTask
            )
            .Verifiable(Times.Exactly(2));
        SetupRemovalRecorded("totp");
        SetupEnrollerName();
        SetupNotice("Removed Authenticator app");

        Assert.True(await RemoveAsync("credential-1", CancellationToken.None));
    }

    [Fact]
    public async Task RemoveAsync_EachSaveLosesItsRace_ThrowsAfterThreeAttempts()
    {
        SetupAccount(CreateAccount());
        var credential = TotpTestData.CreateCredential();
        MockCredentialStore.SetupCredentials(() => [credential]);
        SetupRemove(credential);
        MockStoreManager
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .Throws<StoreConcurrencyException>()
            .Verifiable(Times.Exactly(3));

        await Assert.ThrowsAsync<StoreConcurrencyException>(async () =>
            await RemoveAsync("credential-1", CancellationToken.None)
        );
    }

    [Fact]
    public async Task RemoveAsync_AnotherCredential_ReturnsFalse()
    {
        SetupAccount(CreateAccount());
        MockCredentialStore.SetupCredentials(() => [TotpTestData.CreateCredential()]);

        Assert.False(await RemoveAsync("credential-9", CancellationToken.None));
    }

    [Fact]
    public async Task RemoveAsync_NoAccount_ReturnsFalse()
    {
        SetupAccount(account: null);

        Assert.False(await RemoveAsync("credential-1", CancellationToken.None));
    }

    #endregion
}
