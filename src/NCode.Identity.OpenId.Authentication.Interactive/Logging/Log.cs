// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;

namespace NCode.Identity.OpenId.Authentication.Interactive.Logging;

/// <summary>
/// Provides source-generated, strongly-typed log messages for the
/// <c>NCode.Identity.OpenId.Authentication.Interactive</c> package.
/// </summary>
[ExcludeFromCodeCoverage]
internal static partial class Log
{
    [LoggerMessage(
        EventId = EventIds.RedirectSignInRefused,
        Level = LogLevel.Warning,
        Message = "The redirect sign-in through the connection {ConnectionName} was refused: {Reason}."
    )]
    internal static partial void RedirectSignInRefused(
        this ILogger logger,
        string connectionName,
        string reason
    );

    [LoggerMessage(
        EventId = EventIds.RedirectSignInCallbackUnexplained,
        Level = LogLevel.Information,
        Message = "A callback of the connection {ConnectionName} arrived with no transaction it could complete."
    )]
    internal static partial void RedirectSignInCallbackUnexplained(
        this ILogger logger,
        string connectionName
    );
}
