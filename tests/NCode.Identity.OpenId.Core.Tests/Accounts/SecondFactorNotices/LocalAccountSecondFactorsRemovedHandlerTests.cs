// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Identity.Mail;
using NCode.Identity.OpenId.Accounts.Authentication.SecondFactorNotices;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Authentication.SecondFactors;
using NCode.Identity.OpenId.Core.Tests.Accounts.Totp;
using NCode.Identity.OpenId.Locales;
using NCode.Identity.Settings;
using Xunit;

namespace NCode.Identity.OpenId.Core.Tests.Accounts.SecondFactorNotices;

public sealed class LocalAccountSecondFactorsRemovedHandlerTests : BaseSignedInAccountTests
{
    private static InteractiveLocale Locale { get; } = LocalAccountMailComposerTests.CreateLocale();

    private Mock<IMailSender> MockMailSender { get; }
    private Mock<IMailTransport> MockMailTransport { get; }
    private Mock<IUiLocaleCatalog> MockLocaleCatalog { get; }
    private Mock<ILogger<LocalAccountSecondFactorsRemovedHandler>> MockHandlerLogger { get; }
    private FakeLogger<LocalAccountSecondFactorNotifier> Logger { get; } = new();
    private LocalAccountSecondFactorNotifier Notifier { get; }

    public LocalAccountSecondFactorsRemovedHandlerTests()
    {
        MockMailSender = CreateStrictMock<IMailSender>();
        MockMailTransport = CreateStrictMock<IMailTransport>();
        MockLocaleCatalog = CreateStrictMock<IUiLocaleCatalog>();
        MockHandlerLogger = CreateStrictMock<ILogger<LocalAccountSecondFactorsRemovedHandler>>();
        Notifier = new LocalAccountSecondFactorNotifier(
            MockMailSender.Object,
            MockMailTransport.Object,
            MockLocaleCatalog.Object,
            new FakeTimeProvider(TotpTestData.Now),
            Logger
        );
    }

    // The notifier logs every exception of a notice, a strict mock's refusal included, so a log entry is a notice the
    // test doesn't expect.
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing)
            return;

        Assert.Empty(Logger.Collector.GetSnapshot());
    }

    // A handler that returns before it reads an enroller leaves both setups unread, so a test that never reads one
    // passes isRead: false.
    private IInteractiveSecondFactorEnroller CreateEnroller(
        string kind,
        string displayName,
        bool isRead = true
    )
    {
        var times = isRead ? Times.AtLeastOnce() : Times.AtMostOnce();
        var mockEnroller = CreateStrictMock<IInteractiveSecondFactorEnroller>();
        mockEnroller.SetupGet(x => x.Kind).Returns(kind).Verifiable(times);
        mockEnroller.Setup(x => x.GetDisplayName(Locale)).Returns(displayName).Verifiable(times);
        return mockEnroller.Object;
    }

    private LocalAccountSecondFactorsRemovedHandler CreateHandler(
        params IInteractiveSecondFactorEnroller[] enrollers
    ) => new(Notifier, enrollers, MockHandlerLogger.Object);

    private LocalAccountSecondFactorsRemovedCommand CreateCommand(
        string? email,
        params string[] kinds
    ) => new(MockContext.Object, LocalAccountId, email, kinds);

    [Fact]
    public async Task HandleAsync_KindsOfTheRemoval_MailsTheJoinedNames()
    {
        MockMailTransport.SetupGet(x => x.IsConfigured).Returns(true).Verifiable();
        SetupBranding("Acme");
        MockLocaleCatalog
            .Setup(x => x.Select(MockSettings.Object, It.IsAny<IEnumerable<string>>()))
            .Returns(Locale)
            .Verifiable();
        MockMailSender
            .Setup(x =>
                x.SendAsync(
                    new LocalAccountNoticeMail(
                        Email,
                        "Acme",
                        "Removed subject",
                        "Removed Authenticator app, Recovery codes, unnamed_kind"
                    ),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(ValueTask.CompletedTask)
            .Verifiable();
        var handler = CreateHandler(
            CreateEnroller("totp", "Authenticator app"),
            CreateEnroller("recovery_code", "Recovery codes")
        );

        await handler.HandleAsync(
            CreateCommand(Email, "totp", "recovery_code", "totp", "unnamed_kind"),
            CancellationToken.None
        );
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task HandleAsync_AccountWithoutAnAddress_MailsNothing(string? email)
    {
        var handler = CreateHandler(CreateEnroller("totp", "Authenticator app", isRead: false));

        await handler.HandleAsync(CreateCommand(email, "totp"), CancellationToken.None);
    }

    [Fact]
    public async Task HandleAsync_EnrollerThrows_LogsAndReturns()
    {
        SetupTenantId();
        var mockProvider = CreateStrictMock<IReadOnlySettingCollectionProvider>();
        mockProvider.SetupGet(x => x.Collection).Returns(MockSettings.Object).Verifiable();
        MockTenant.SetupGet(x => x.SettingsProvider).Returns(mockProvider.Object).Verifiable();
        MockLocaleCatalog
            .Setup(x => x.Select(MockSettings.Object, It.IsAny<IEnumerable<string>>()))
            .Returns(Locale)
            .Verifiable();
        var mockEnroller = CreateStrictMock<IInteractiveSecondFactorEnroller>();
        mockEnroller.SetupGet(x => x.Kind).Returns("totp").Verifiable();
        mockEnroller
            .Setup(x => x.GetDisplayName(Locale))
            .Throws(new InvalidOperationException("The enroller failed."))
            .Verifiable();
        MockHandlerLogger.Setup(x => x.IsEnabled(LogLevel.Error)).Returns(true).Verifiable();
        MockHandlerLogger
            .Setup(x =>
                x.Log(
                    LogLevel.Error,
                    It.IsAny<EventId>(),
                    It.IsAny<It.IsAnyType>(),
                    It.IsAny<InvalidOperationException>(),
                    It.IsAny<Func<It.IsAnyType, Exception?, string>>()
                )
            )
            .Verifiable(Times.Once());
        var handler = CreateHandler(mockEnroller.Object);

        await handler.HandleAsync(CreateCommand(Email, "totp"), CancellationToken.None);
    }
}
