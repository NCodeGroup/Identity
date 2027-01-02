// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging;
using NCode.Identity.OpenId.Accounts.Authentication.Logging;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Authentication.SecondFactors;
using NCode.Mediator;

namespace NCode.Identity.OpenId.Accounts.Authentication.SecondFactorNotices;

/// <summary>
/// Handles <see cref="LocalAccountSecondFactorsRemovedCommand"/> by mailing the account that an administrator removed
/// its second factors. The mail names each distinct kind, by the display name of its
/// <see cref="IInteractiveSecondFactorEnroller"/> in the locale of the tenant, or by the kind itself when no enroller
/// names it. An account without an address is mailed nothing.
/// </summary>
// See ADR-1566.
internal sealed class LocalAccountSecondFactorsRemovedHandler(
    LocalAccountSecondFactorNotifier notifier,
    IEnumerable<IInteractiveSecondFactorEnroller> enrollers,
    ILogger<LocalAccountSecondFactorsRemovedHandler> logger
) : ICommandHandler<LocalAccountSecondFactorsRemovedCommand>
{
    /// <summary>
    /// Gets the notifier that mails the account.
    /// </summary>
    private LocalAccountSecondFactorNotifier Notifier { get; } = notifier;

    /// <summary>
    /// Gets the enrollers whose display names word the kinds.
    /// </summary>
    private IEnumerable<IInteractiveSecondFactorEnroller> Enrollers { get; } = enrollers;

    /// <summary>
    /// Gets the logger that records a notice that failed.
    /// </summary>
    private ILogger Logger { get; } = logger;

    /// <inheritdoc />
    public async ValueTask HandleAsync(
        LocalAccountSecondFactorsRemovedCommand command,
        CancellationToken cancellationToken
    )
    {
        if (string.IsNullOrEmpty(command.Email) || command.Kinds.Count == 0)
        {
            return;
        }

        try
        {
            var locale = Notifier.GetTenantLocale(command.OpenIdContext);
            var names = new List<string>(command.Kinds.Count);
            foreach (var kind in command.Kinds)
            {
                var name = GetKindName(kind, locale);
                if (!names.Contains(name, StringComparer.Ordinal))
                {
                    names.Add(name);
                }
            }

            var kindNames = string.Join(", ", names);
            await Notifier.NotifyRemovedAsync(
                command.OpenIdContext,
                command.Email,
                command.LocalAccountId,
                locale,
                kindNames
            );
        }
        catch (Exception exception)
        {
            // The removal is committed, so no failure of its notice reaches the response. See ADR-1351.
            var tenantId = command.OpenIdContext.Tenant.TenantId;
            Logger.SecondFactorsRemovedNoticeFailed(exception, tenantId, command.LocalAccountId);
        }
    }

    /// <summary>
    /// Names a kind in the language of a locale.
    /// </summary>
    /// <param name="kind">The kind of a removed second factor.</param>
    /// <param name="locale">The locale whose messages word the name.</param>
    /// <returns>The display name of the kind's enroller, or the kind itself when no enroller names it.</returns>
    private string GetKindName(string kind, InteractiveLocale locale)
    {
        foreach (var enroller in Enrollers)
        {
            if (string.Equals(enroller.Kind, kind, StringComparison.Ordinal))
            {
                return enroller.GetDisplayName(locale);
            }
        }

        return kind;
    }
}
