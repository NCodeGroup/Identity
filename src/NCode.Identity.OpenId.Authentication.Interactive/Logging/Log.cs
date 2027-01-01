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
}
