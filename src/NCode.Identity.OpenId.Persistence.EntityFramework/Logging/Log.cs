// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Logging;

/// <summary>
/// Provides source-generated, strongly-typed log messages for the
/// <c>NCode.Identity.OpenId.Persistence.EntityFramework</c> package.
/// </summary>
[ExcludeFromCodeCoverage]
internal static partial class Log
{
    [LoggerMessage(
        EventId = EventIds.SavedCallbackFailed,
        Level = LogLevel.Error,
        Message = "A callback registered to run after a unit of work commits failed; the committed change stands and the later callbacks still run."
    )]
    internal static partial void SavedCallbackFailed(this ILogger logger, Exception exception);
}
