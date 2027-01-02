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
        Message = "The limit on authenticators could not be enforced for local account '{LocalAccountId}' in tenant '{TenantId}', so its authenticators are kept."
    )]
    internal static partial void AuthenticatorLimitCheckFailed(
        this ILogger logger,
        Exception exception,
        string tenantId,
        string localAccountId
    );

    /// <summary>
    /// Logs that the result of a second-factor code could not be saved, because other requests changed the account's
    /// authenticators at each attempt.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="exception">The conflict of the last attempt.</param>
    /// <param name="tenantId">The identifier of the tenant.</param>
    /// <param name="localAccountId">The identifier of the local account.</param>
    [LoggerMessage(
        EventId = EventIds.SecondFactorCodeNotSaved,
        Level = LogLevel.Warning,
        Message = "The result of a second-factor code could not be saved for local account '{LocalAccountId}' in tenant '{TenantId}', because other requests kept changing its authenticators, so the code is refused."
    )]
    internal static partial void SecondFactorCodeNotSaved(
        this ILogger logger,
        Exception exception,
        string tenantId,
        string localAccountId
    );

    /// <summary>
    /// Logs that the record of a pending enrollment could not be read, because it is malformed or its secret can't be
    /// unprotected.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="exception">The failure, or <see langword="null"/> when the record holds the JSON literal
    /// <c>null</c>.</param>
    /// <param name="tenantId">The identifier of the tenant.</param>
    /// <param name="localAccountId">The identifier of the local account.</param>
    [LoggerMessage(
        EventId = EventIds.PendingEnrollmentNotRead,
        Level = LogLevel.Warning,
        Message = "The pending enrollment of a second factor of local account '{LocalAccountId}' in tenant '{TenantId}' could not be read, so it has ended."
    )]
    internal static partial void PendingEnrollmentNotRead(
        this ILogger logger,
        Exception? exception,
        string tenantId,
        string localAccountId
    );

    /// <summary>
    /// Logs that the record of a mailed code could not be read, because it is malformed.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="exception">The failure, or <see langword="null"/> when the record holds the JSON literal
    /// <c>null</c>.</param>
    /// <param name="tenantId">The identifier of the tenant.</param>
    [LoggerMessage(
        EventId = EventIds.EmailCodeNotRead,
        Level = LogLevel.Warning,
        Message = "The record of a mailed code in tenant '{TenantId}' could not be read, so the code is refused."
    )]
    internal static partial void EmailCodeNotRead(
        this ILogger logger,
        Exception? exception,
        string tenantId
    );

    /// <summary>
    /// Logs that the mail about removed second factors could not be queued.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="exception">The failure.</param>
    /// <param name="tenantId">The identifier of the tenant.</param>
    /// <param name="localAccountId">The identifier of the local account.</param>
    [LoggerMessage(
        EventId = EventIds.SecondFactorsRemovedNoticeFailed,
        Level = LogLevel.Error,
        Message = "The mail about the removed second factors of local account '{LocalAccountId}' in tenant '{TenantId}' could not be queued."
    )]
    internal static partial void SecondFactorsRemovedNoticeFailed(
        this ILogger logger,
        Exception exception,
        string tenantId,
        string localAccountId
    );
}
