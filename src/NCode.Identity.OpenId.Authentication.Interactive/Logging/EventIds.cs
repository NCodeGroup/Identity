// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Authentication.Interactive.Logging;

/// <summary>
/// Defines the reserved logging event IDs for the <c>NCode.Identity.OpenId.Authentication.Interactive</c> package.
/// </summary>
/// <remarks>
/// This package reserves the <c>40000</c>–<c>40999</c> band per the logging conventions. Values are append-only: never
/// renumber or reuse a shipped identifier.
/// </remarks>
internal static class EventIds
{
    private const int Base = 40000;

    /// <summary>
    /// Identifies the warning that a redirect sign-in through a connection was refused.
    /// </summary>
    public const int RedirectSignInRefused = Base + 1;

    /// <summary>
    /// Identifies the event that a connection's callback arrived with no transaction it could complete.
    /// </summary>
    public const int RedirectSignInCallbackUnexplained = Base + 2;
}
