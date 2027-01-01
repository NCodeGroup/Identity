// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;

namespace NCode.Identity.OpenId.Accounts.Authentication.Logging;

/// <summary>
/// Provides source-generated, strongly-typed log messages for the <c>NCode.Identity.OpenId.Accounts.Authentication</c>
/// package.
/// </summary>
[ExcludeFromCodeCoverage]
internal static partial class Log
{
    /// <summary>
    /// Logs that the mail about a changed second factor could not be queued.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="exception">The failure.</param>
    /// <param name="tenantId">The identifier of the tenant.</param>
    /// <param name="localAccountId">The identifier of the local account.</param>
    [LoggerMessage(
        EventId = EventIds.SecondFactorNoticeFailed,
        Level = LogLevel.Error,
        Message = "The mail about the changed second factor of local account '{LocalAccountId}' in tenant '{TenantId}' could not be queued."
    )]
    internal static partial void SecondFactorNoticeFailed(
        this ILogger logger,
        Exception exception,
        string tenantId,
        string localAccountId
    );

    /// <summary>
    /// Logs that the limit on authenticators could not be enforced after a confirmation.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="exception">The failure.</param>
    /// <param name="tenantId">The identifier of the tenant.</param>
    /// <param name="localAccountId">The identifier of the local account.</param>
    [LoggerMessage(
        EventId = EventIds.AuthenticatorLimitCheckFailed,
        Level = LogLevel.Error,
        Message = "The limit on authenticators could not be enforced for local account '{LocalAccountId}' in tenant '{TenantId}', so the stored authenticator is kept."
    )]
    internal static partial void AuthenticatorLimitCheckFailed(
        this ILogger logger,
        Exception exception,
        string tenantId,
        string localAccountId
    );
}
