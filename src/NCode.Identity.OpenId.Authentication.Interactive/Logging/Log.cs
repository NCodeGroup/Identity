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
        Message = "The completed factor could not be recorded in the session's proof for subject '{SubjectId}' in tenant '{TenantId}', so the next change asks for it again."
    )]
    internal static partial void SessionProofNotRecorded(
        this ILogger logger,
        Exception exception,
        string tenantId,
        string subjectId
    );
}
