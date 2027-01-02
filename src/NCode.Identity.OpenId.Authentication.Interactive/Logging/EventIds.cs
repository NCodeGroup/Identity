// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Authentication.Interactive.Logging;

/// <summary>
/// Defines the reserved logging event IDs for the <c>NCode.Identity.OpenId.Authentication.Interactive</c> package.
/// </summary>
/// <remarks>
/// This package reserves the <c>41000</c>–<c>41999</c> band per the logging conventions. Values are append-only: never
/// renumber or reuse a shipped identifier. Each constant is named exactly as the <c>Log</c> method it identifies.
/// </remarks>
internal static class EventIds
{
    /// <summary>
    /// The first identifier of the package's band.
    /// </summary>
    private const int Base = 41000;

    /// <summary>
    /// Identifies the error that a sign-in, a confirmed password or a completed factor could not be recorded in a
    /// session's proof.
    /// </summary>
    public const int SessionProofNotRecorded = Base + 1;

    /// <summary>
    /// Identifies the warning that the record of a session's proof could not be read.
    /// </summary>
    public const int SessionProofNotRead = Base + 2;

    /// <summary>
    /// Identifies the warning that a redirect sign-in through a connection was refused.
    /// </summary>
    public const int RedirectSignInRefused = Base + 3;

    /// <summary>
    /// Identifies the event that a connection's callback arrived with no transaction it could complete.
    /// </summary>
    public const int RedirectSignInCallbackUnexplained = Base + 4;

    /// <summary>
    /// Identifies the warning that a connection's callback named a connection the sign-in can no longer use.
    /// </summary>
    public const int RedirectSignInConnectionUnavailable = Base + 5;

    /// <summary>
    /// Identifies the event that a callback was refused because its connection accepts no form post.
    /// </summary>
    public const int RedirectSignInMethodRefused = Base + 6;

    /// <summary>
    /// Identifies the warning that a redirect sign-in through a connection could not begin.
    /// </summary>
    public const int RedirectSignInBeginFailed = Base + 7;

    /// <summary>
    /// Identifies the warning that a redirect sign-in through a connection could not complete.
    /// </summary>
    public const int RedirectSignInCompleteFailed = Base + 8;
}
