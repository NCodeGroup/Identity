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
using NCode.Identity.OpenId.Locales;
using NCode.Identity.Persistence;

namespace NCode.Identity.OpenId.Accounts.Authentication.SecondFactorNotices;

/// <summary>
/// Mails the address of an account when a second factor of it is added or removed, a new set of recovery codes is
/// issued for it, or a recovery code signs in to it. The mail follows the committed change on its own bounded token,
/// and a failure to queue it is logged, never thrown. An account without an address, and a host without a mail
/// transport, are mailed nothing.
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
    IUiLocaleCatalog uiLocaleCatalog,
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
    /// Gets the catalog that selects the locale of a notice no page's locale words.
    /// </summary>
    private IUiLocaleCatalog UiLocaleCatalog { get; } = uiLocaleCatalog;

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
    )
    {
        var body = string.Format(
            CultureInfo.InvariantCulture,
            locale.Messages.SecondFactorAddedMailBodyFormat,
            kindName
        );
        return NotifyAsync(
            openIdContext,
            account,
            locale.Messages.SecondFactorAddedMailSubject,
            body
        );
    }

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
    ) => NotifyRemovedAsync(openIdContext, account.Email, account.LocalAccountId, locale, kindName);

    /// <summary>
    /// Mails an address that a second factor was removed from its account.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> of the request.</param>
    /// <param name="email">The address of the account, or <see langword="null"/> when it has none.</param>
    /// <param name="localAccountId">The identifier of the account that held the second factor.</param>
    /// <param name="locale">The locale whose messages word the mail.</param>
    /// <param name="kindName">The name of the second factor's kind, or the names of its kinds, in the wording of the
    /// locale.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    public ValueTask NotifyRemovedAsync(
        OpenIdContext openIdContext,
        string? email,
        string localAccountId,
        InteractiveLocale locale,
        string kindName
    )
    {
        var body = string.Format(
            CultureInfo.InvariantCulture,
            locale.Messages.SecondFactorRemovedMailBodyFormat,
            kindName
        );
        return NotifyAsync(
            openIdContext,
            email,
            localAccountId,
            locale.Messages.SecondFactorRemovedMailSubject,
            body
        );
    }

    /// <summary>
    /// Selects the locale of a tenant for a notice that no page's locale words.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> of the request.</param>
    /// <returns>The locale the tenant's settings select when the end user states no preference.</returns>
    public InteractiveLocale GetTenantLocale(OpenIdContext openIdContext)
    {
        var settings = openIdContext.Tenant.SettingsProvider.Collection;
        var locale = UiLocaleCatalog.Select(settings, []);

        // The interactive surface refuses a catalog with any other kind of locale when the host starts.
        return (InteractiveLocale)locale;
    }

    /// <summary>
    /// Mails the account that a new set of recovery codes was generated for it. The mail holds no code.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> of the request.</param>
    /// <param name="account">The account that holds the set.</param>
    /// <param name="locale">The locale whose messages word the mail.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    public ValueTask NotifyRecoveryCodesIssuedAsync(
        OpenIdContext openIdContext,
        PersistedLocalAccount account,
        InteractiveLocale locale
    ) =>
        NotifyAsync(
            openIdContext,
            account,
            locale.Messages.RecoveryCodesMailSubject,
            locale.Messages.RecoveryCodesMailBody
        );

    /// <summary>
    /// Mails the account that a recovery code signed in to it, in the locale of its tenant. The mail holds no code.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> of the request.</param>
    /// <param name="account">The account that holds the set.</param>
    /// <param name="remainingCodes">The count of codes the set holds after the code was spent.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    public async ValueTask NotifyRecoveryCodeUsedAsync(
        OpenIdContext openIdContext,
        PersistedLocalAccount account,
        int remainingCodes
    )
    {
        // The locale is selected only for a notice that can be mailed.
        if (!CanMail(account))
        {
            return;
        }

        var locale = GetTenantLocale(openIdContext);
        var body = string.Format(
            CultureInfo.InvariantCulture,
            locale.Messages.RecoveryCodeUsedMailBodyFormat,
            remainingCodes
        );
        await NotifyAsync(
            openIdContext,
            account,
            locale.Messages.RecoveryCodeUsedMailSubject,
            body
        );
    }

    /// <summary>
    /// Tells whether a notice for the account can be mailed: the account has an address and the host sends mail.
    /// </summary>
    /// <param name="account">The account whose address is mailed.</param>
    /// <returns><see langword="true"/> when the account has an address and a mail transport is configured.</returns>
    private bool CanMail(PersistedLocalAccount account) =>
        !string.IsNullOrEmpty(account.Email) && MailTransport.IsConfigured;

    /// <summary>
    /// Queues a notice for the address of the account.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> of the request.</param>
    /// <param name="account">The account whose address is mailed.</param>
    /// <param name="subject">The subject of the mail.</param>
    /// <param name="body">The finished body of the mail.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    private ValueTask NotifyAsync(
        OpenIdContext openIdContext,
        PersistedLocalAccount account,
        string subject,
        string body
    ) => NotifyAsync(openIdContext, account.Email, account.LocalAccountId, subject, body);

    /// <summary>
    /// Queues a notice for an address.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> of the request.</param>
    /// <param name="email">The address that is mailed, or <see langword="null"/> when the account has none.</param>
    /// <param name="localAccountId">The identifier of the account, which a failure to queue the notice logs.</param>
    /// <param name="subject">The subject of the mail.</param>
    /// <param name="body">The finished body of the mail.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    private async ValueTask NotifyAsync(
        OpenIdContext openIdContext,
        string? email,
        string localAccountId,
        string subject,
        string body
    )
    {
        if (string.IsNullOrEmpty(email) || !MailTransport.IsConfigured)
        {
            return;
        }

        var tenant = openIdContext.Tenant;
        try
        {
            var settings = tenant.SettingsProvider.Collection;
            var fromDisplayName = TenantDisplayNames.GetOrDefault(settings);
            var mail = new LocalAccountNoticeMail(email, fromDisplayName, subject, body);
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
            Logger.SecondFactorNoticeFailed(exception, tenantId, localAccountId);
        }
    }
}
