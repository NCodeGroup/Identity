// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Logging;

/// <summary>
/// Defines the reserved logging event IDs for the <c>NCode.Identity.OpenId.Persistence.EntityFramework</c> package.
/// </summary>
/// <remarks>
/// This package reserves the <c>5000</c>–<c>5999</c> band per the logging conventions. Values are append-only: never
/// renumber or reuse a shipped identifier.
/// </remarks>
internal static class EventIds
{
    private const int Base = 5000;

    /// <summary>
    /// Identifies the error that a callback registered to run after a unit of work commits threw.
    /// </summary>
    public const int SavedCallbackFailed = Base + 1;
}
