// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;

namespace NCode.Identity.Coordination.Logging;

/// <summary>
/// Provides source-generated, strongly-typed log messages for the <c>NCode.Identity.Coordination</c> package.
/// </summary>
[ExcludeFromCodeCoverage]
internal static partial class Log
{
    [LoggerMessage(
        EventId = EventIds.DispatchWakeNotPublished,
        Level = LogLevel.Warning,
        Message = "The wake of the dispatch drainers was not published; they find the committed jobs at their next poll."
    )]
    internal static partial void DispatchWakeNotPublished(this ILogger logger, Exception exception);
}
