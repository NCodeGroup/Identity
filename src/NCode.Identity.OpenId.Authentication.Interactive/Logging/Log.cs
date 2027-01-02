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
    /// <summary>
    /// Logs that a sign-in, a confirmed password or a completed factor could not be recorded in a session's proof.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="exception">The failure.</param>
    /// <param name="tenantId">The identifier of the tenant.</param>
    /// <param name="subjectId">The identifier of the subject.</param>
    [LoggerMessage(
        EventId = EventIds.SessionProofNotRecorded,
        Level = LogLevel.Error,
        Message = "The recent proof of subject '{SubjectId}' in tenant '{TenantId}' could not be recorded for their session, so the next change of second factors asks for it again."
    )]
    internal static partial void SessionProofNotRecorded(
        this ILogger logger,
        Exception exception,
        string tenantId,
        string subjectId
    );

    /// <summary>
    /// Logs that the record of a session's proof could not be read, because it is malformed.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="exception">The failure, or <see langword="null"/> when the record holds the JSON literal
    /// <c>null</c>.</param>
    /// <param name="tenantId">The identifier of the tenant.</param>
    [LoggerMessage(
        EventId = EventIds.SessionProofNotRead,
        Level = LogLevel.Warning,
        Message = "The recent proof of a session in tenant '{TenantId}' could not be read, so the next change of second factors asks for it again."
    )]
    internal static partial void SessionProofNotRead(
        this ILogger logger,
        Exception? exception,
        string tenantId
    );

    /// <summary>
    /// Logs that a redirect sign-in through a connection was refused.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="connectionName">The name of the connection.</param>
    /// <param name="reason">The server-controlled reason for the refusal.</param>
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

    /// <summary>
    /// Logs that a connection's callback arrived with no transaction it could complete.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="connectionName">The name of the connection.</param>
    /// <param name="reason">The server-controlled reason the callback could not be completed.</param>
    [LoggerMessage(
        EventId = EventIds.RedirectSignInCallbackUnexplained,
        Level = LogLevel.Information,
        Message = "A callback of the connection {ConnectionName} arrived with no transaction it could complete: {Reason}."
    )]
    internal static partial void RedirectSignInCallbackUnexplained(
        this ILogger logger,
        string connectionName,
        string reason
    );

    /// <summary>
    /// Logs that a connection's callback was redirected back because the sign-in can no longer use the connection.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="connectionName">The name of the connection.</param>
    [LoggerMessage(
        EventId = EventIds.RedirectSignInConnectionUnavailable,
        Level = LogLevel.Warning,
        Message = "A callback of the connection {ConnectionName} was refused because the sign-in can no longer use the connection."
    )]
    internal static partial void RedirectSignInConnectionUnavailable(
        this ILogger logger,
        string connectionName
    );

    /// <summary>
    /// Logs that a callback was refused because its connection accepts no form post.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="connectionName">The name of the connection.</param>
    [LoggerMessage(
        EventId = EventIds.RedirectSignInMethodRefused,
        Level = LogLevel.Information,
        Message = "A form post to the callback of the connection {ConnectionName} was refused because the connection accepts none."
    )]
    internal static partial void RedirectSignInMethodRefused(
        this ILogger logger,
        string connectionName
    );

    /// <summary>
    /// Logs that a redirect sign-in through a connection could not begin.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="exception">The exception that kept the sign-in from beginning.</param>
    /// <param name="connectionName">The name of the connection.</param>
    [LoggerMessage(
        EventId = EventIds.RedirectSignInBeginFailed,
        Level = LogLevel.Warning,
        Message = "The redirect sign-in through the connection {ConnectionName} could not begin."
    )]
    internal static partial void RedirectSignInBeginFailed(
        this ILogger logger,
        Exception exception,
        string connectionName
    );

    /// <summary>
    /// Logs that a redirect sign-in through a connection could not complete.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="exception">The exception that kept the sign-in from completing.</param>
    /// <param name="connectionName">The name of the connection.</param>
    [LoggerMessage(
        EventId = EventIds.RedirectSignInCompleteFailed,
        Level = LogLevel.Warning,
        Message = "The redirect sign-in through the connection {ConnectionName} could not complete."
    )]
    internal static partial void RedirectSignInCompleteFailed(
        this ILogger logger,
        Exception exception,
        string connectionName
    );
}
