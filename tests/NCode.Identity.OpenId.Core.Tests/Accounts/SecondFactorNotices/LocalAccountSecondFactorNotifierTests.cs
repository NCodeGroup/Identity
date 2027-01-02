// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Identity.Mail;
using NCode.Identity.OpenId.Accounts.Authentication.SecondFactorNotices;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Core.Tests.Accounts.Totp;
using NCode.Identity.OpenId.Locales;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Accounts.SecondFactorNotices;

public sealed class LocalAccountSecondFactorNotifierTests : BaseSignedInAccountTests
{
    private const string KindName = "Authenticator app";

    private static InteractiveLocale Locale { get; } = LocalAccountMailComposerTests.CreateLocale();

    private Mock<IMailSender> MockMailSender { get; }
    private Mock<IMailTransport> MockMailTransport { get; }
    private Mock<IUiLocaleCatalog> MockLocaleCatalog { get; }
    private FakeLogger<LocalAccountSecondFactorNotifier> Logger { get; } = new();
    private LocalAccountSecondFactorNotifier Notifier { get; }

    public LocalAccountSecondFactorNotifierTests()
    {
        MockMailSender = CreateStrictMock<IMailSender>();
        MockMailTransport = CreateStrictMock<IMailTransport>();
        MockLocaleCatalog = CreateStrictMock<IUiLocaleCatalog>();
        Notifier = new LocalAccountSecondFactorNotifier(
            MockMailSender.Object,
            MockMailTransport.Object,
            MockLocaleCatalog.Object,
            new FakeTimeProvider(TotpTestData.Now),
            Logger
        );
    }

    // The notifier logs every exception of a notice, a strict mock's refusal included, so a log entry that no test read
    // and cleared is a notice the test doesn't expect.
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing)
            return;

        Assert.Empty(Logger.Collector.GetSnapshot());
    }

    private void SetupTransport(bool isConfigured) =>
        MockMailTransport.SetupGet(x => x.IsConfigured).Returns(isConfigured).Verifiable();

    private void SetupSend(LocalAccountNoticeMail expected) =>
        MockMailSender
            .Setup(x =>
                x.SendAsync(
                    expected,
                    It.Is<CancellationToken>(token =>
                        token.CanBeCanceled && !token.IsCancellationRequested
                    )
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();

    private void SetupNoSend() =>
        MockMailSender
            .Setup(x =>
                x.SendAsync(It.IsAny<LocalAccountNoticeMail>(), It.IsAny<CancellationToken>())
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable(Times.Never());

    #region NotifyAddedAsync Tests

    [Fact]
    public async Task NotifyAddedAsync_AccountWithAnAddress_QueuesTheNoticeOnATokenOfItsOwn()
    {
        SetupTransport(isConfigured: true);
        SetupBranding("Acme");
        SetupSend(
            new LocalAccountNoticeMail(Email, "Acme", "Added subject", "Added Authenticator app")
        );

        await Notifier.NotifyAddedAsync(MockContext.Object, CreateAccount(), Locale, KindName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task NotifyAddedAsync_AccountWithoutAnAddress_QueuesNothing(string? email)
    {
        SetupNoSend();

        await Notifier.NotifyAddedAsync(
            MockContext.Object,
            CreateAccount(email: email),
            Locale,
            KindName
        );
    }

    [Fact]
    public async Task NotifyAddedAsync_NoMailTransport_QueuesNothing()
    {
        SetupTransport(isConfigured: false);
        SetupNoSend();

        await Notifier.NotifyAddedAsync(MockContext.Object, CreateAccount(), Locale, KindName);
    }

    [Fact]
    public async Task NotifyAddedAsync_QueueFails_LogsAndDoesNotThrow()
    {
        SetupTransport(isConfigured: true);
        SetupBranding(string.Empty);
        MockTenant.SetupGet(x => x.TenantId).Returns(TenantId).Verifiable();
        var exception = new InvalidOperationException("The queue is full.");
        MockMailSender
            .Setup(x =>
                x.SendAsync(It.IsAny<LocalAccountNoticeMail>(), It.IsAny<CancellationToken>())
            )
            .Throws(exception)
            .Verifiable();

        await Notifier.NotifyAddedAsync(MockContext.Object, CreateAccount(), Locale, KindName);

        var record = Assert.Single(Logger.Collector.GetSnapshot());
        Assert.Equal(40001, record.Id.Id);
        Assert.Equal(LogLevel.Error, record.Level);
        Assert.Same(exception, record.Exception);
        Assert.DoesNotContain(Email, record.Message, StringComparison.Ordinal);
        Logger.Collector.Clear();
    }

    #endregion

    #region NotifyRemovedAsync Tests

    [Fact]
    public async Task NotifyRemovedAsync_BrandWithoutAName_QueuesTheNoticeWithoutAFromName()
    {
        SetupTransport(isConfigured: true);
        SetupBranding(string.Empty);
        SetupSend(
            new LocalAccountNoticeMail(Email, null, "Removed subject", "Removed Authenticator app")
        );

        await Notifier.NotifyRemovedAsync(MockContext.Object, CreateAccount(), Locale, KindName);
    }

    #endregion

    #region Recovery code notice Tests

    [Fact]
    public async Task NotifyRecoveryCodesIssuedAsync_ConfiguredTransport_QueuesTheNotice()
    {
        SetupTransport(isConfigured: true);
        SetupBranding("Acme");
        SetupSend(
            new LocalAccountNoticeMail(
                Email,
                "Acme",
                "RecoveryCodesMailSubject",
                "RecoveryCodesMailBody"
            )
        );

        await Notifier.NotifyRecoveryCodesIssuedAsync(
            MockContext.Object,
            CreateAccount(),
            Locale
        );
    }

    [Fact]
    public async Task NotifyRecoveryCodeUsedAsync_ConfiguredTransport_SaysTheCodesLeft()
    {
        SetupTransport(isConfigured: true);
        SetupBranding("Acme");
        MockLocaleCatalog
            .Setup(x => x.Select(MockSettings.Object, It.IsAny<IEnumerable<string>>()))
            .Returns(Locale)
            .Verifiable();
        SetupSend(
            new LocalAccountNoticeMail(
                Email,
                "Acme",
                "RecoveryCodeUsedMailSubject",
                "RecoveryCodeUsedMailBodyFormat 7"
            )
        );

        await Notifier.NotifyRecoveryCodeUsedAsync(MockContext.Object, CreateAccount(), 7);
    }

    #endregion
}
