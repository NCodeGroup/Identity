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
}
