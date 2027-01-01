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
