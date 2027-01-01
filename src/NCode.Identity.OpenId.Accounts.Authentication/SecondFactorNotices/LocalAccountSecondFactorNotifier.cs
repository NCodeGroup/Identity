// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.Extensions.Logging;
using NCode.Identity.Mail;
using NCode.Identity.OpenId.Accounts.Authentication.Logging;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.Persistence;

namespace NCode.Identity.OpenId.Accounts.Authentication.SecondFactorNotices;

/// <summary>
/// Mails the address of an account when a second factor of it is added or removed. The mail follows the committed
/// change on its own bounded token, and a failure to queue it is logged, never thrown. An account without an address,
/// and a host without a mail transport, are mailed nothing.
/// </summary>
// See ADR-1351 and ADR-1566.
[SuppressMessage(
    "Design",
    "NCID0003",
    Justification = "The work follows a committed change and runs on its own bounded token, so no caller can pass a token that drops it (ADR-1351)."
)]
internal sealed class LocalAccountSecondFactorNotifier(
    IMailSender mailSender,
    IMailTransport mailTransport,
    TimeProvider timeProvider,
    ILogger<LocalAccountSecondFactorNotifier> logger
)
{
    /// <summary>
    /// Gets the sender that queues a mail.
    /// </summary>
    private IMailSender MailSender { get; } = mailSender;

    /// <summary>
    /// Gets the transport that tells whether the host sends mail.
    /// </summary>
    private IMailTransport MailTransport { get; } = mailTransport;

    /// <summary>
    /// Gets the clock that bounds the time a notice takes to queue.
    /// </summary>
    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <summary>
    /// Gets the logger of the notices that could not be queued.
    /// </summary>
    private ILogger<LocalAccountSecondFactorNotifier> Logger { get; } = logger;

    /// <summary>
    /// Mails the account that a second factor was added to it.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> of the request.</param>
    /// <param name="account">The account that holds the second factor.</param>
    /// <param name="locale">The locale whose messages word the mail.</param>
    /// <param name="kindName">The name of the second factor's kind, in the wording of the locale.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    public ValueTask NotifyAddedAsync(
        OpenIdContext openIdContext,
        PersistedLocalAccount account,
        InteractiveLocale locale,
        string kindName
    ) =>
        NotifyAsync(
            openIdContext,
            account,
            locale.Messages.SecondFactorAddedMailSubject,
            locale.Messages.SecondFactorAddedMailBodyFormat,
            kindName
        );

    /// <summary>
    /// Mails the account that a second factor was removed from it.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> of the request.</param>
    /// <param name="account">The account that held the second factor.</param>
    /// <param name="locale">The locale whose messages word the mail.</param>
    /// <param name="kindName">The name of the second factor's kind, in the wording of the locale.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    public ValueTask NotifyRemovedAsync(
        OpenIdContext openIdContext,
        PersistedLocalAccount account,
        InteractiveLocale locale,
        string kindName
    ) =>
        NotifyAsync(
            openIdContext,
            account,
            locale.Messages.SecondFactorRemovedMailSubject,
            locale.Messages.SecondFactorRemovedMailBodyFormat,
            kindName
        );

    /// <summary>
    /// Queues a notice for the address of the account.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> of the request.</param>
    /// <param name="account">The account whose address is mailed.</param>
    /// <param name="subject">The subject of the mail.</param>
    /// <param name="bodyFormat">The composite format of the body, whose only item is the kind's name.</param>
    /// <param name="kindName">The name of the second factor's kind.</param>
    private async ValueTask NotifyAsync(
        OpenIdContext openIdContext,
        PersistedLocalAccount account,
        string subject,
        string bodyFormat,
        string kindName
    )
    {
        if (string.IsNullOrEmpty(account.Email) || !MailTransport.IsConfigured)
        {
            return;
        }

        var tenant = openIdContext.Tenant;
        try
        {
            var settings = tenant.SettingsProvider.Collection;
            var displayName = settings.GetValue(InteractiveSettingKeys.BrandingDisplayName);
            var fromDisplayName = string.IsNullOrEmpty(displayName) ? null : displayName;
            var body = string.Format(CultureInfo.InvariantCulture, bodyFormat, kindName);
            var mail = new LocalAccountNoticeMail(account.Email, fromDisplayName, subject, body);
            await PostCommitWork.RunAsync(
                TimeProvider,
                static (state, cancellationToken) =>
                    state.MailSender.SendAsync(state.Mail, cancellationToken),
                (MailSender, Mail: mail)
            );
        }
        catch (Exception exception)
        {
            // The change is committed and no caller token reaches the mail, so every failure, its bound included, is
            // logged.
            var tenantId = tenant.TenantId;
            Logger.SecondFactorNoticeFailed(exception, tenantId, account.LocalAccountId);
        }
    }
}
