// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Moq;
using NCode.Identity.Mail;
using NCode.Identity.OpenId.Accounts.Authentication.SecondFactorNotices;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.Settings;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Accounts.SecondFactorNotices;

public sealed class LocalAccountSecondFactorNotifierTests : BaseSignedInAccountTests
{
    private const string KindName = "Authenticator app";

    private static InteractiveLocale Locale { get; } = LocalAccountMailComposerTests.CreateLocale();

    private Mock<IMailSender> MockMailSender { get; }
    private Mock<IMailTransport> MockMailTransport { get; }
    private FakeLogger<LocalAccountSecondFactorNotifier> Logger { get; } = new();
    private LocalAccountSecondFactorNotifier Notifier { get; }

    public LocalAccountSecondFactorNotifierTests()
    {
        MockMailSender = CreateStrictMock<IMailSender>();
        MockMailTransport = CreateStrictMock<IMailTransport>();
        Notifier = new LocalAccountSecondFactorNotifier(
            MockMailSender.Object,
            MockMailTransport.Object,
            TimeProvider.System,
            Logger
        );
    }

    private void SetupTransport(bool isConfigured) =>
        MockMailTransport.SetupGet(x => x.IsConfigured).Returns(isConfigured).Verifiable();

    private void SetupBranding(string displayName)
    {
        var mockProvider = CreateStrictMock<IReadOnlySettingCollectionProvider>();
        mockProvider.SetupGet(x => x.Collection).Returns(MockSettings.Object).Verifiable();
        MockTenant.SetupGet(x => x.SettingsProvider).Returns(mockProvider.Object).Verifiable();
        MockContext.SetupGet(x => x.Tenant).Returns(MockTenant.Object).Verifiable();
        MockSettings
            .Setup(x => x.GetValue(InteractiveSettingKeys.BrandingDisplayName))
            .Returns(displayName)
            .Verifiable();
    }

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
        Assert.Equal(LogLevel.Error, record.Level);
        Assert.Same(exception, record.Exception);
        Assert.DoesNotContain(Email, record.Message, StringComparison.Ordinal);
    }

    #endregion

    #region NotifyRemovedAsync Tests

    [Fact]
    public async Task NotifyRemovedAsync_BrandWithoutAName_QueuesTheNoticeWithTheTransportsSender()
    {
        SetupTransport(isConfigured: true);
        SetupBranding(string.Empty);
        SetupSend(
            new LocalAccountNoticeMail(Email, null, "Removed subject", "Removed Authenticator app")
        );

        await Notifier.NotifyRemovedAsync(MockContext.Object, CreateAccount(), Locale, KindName);
    }

    #endregion
}
