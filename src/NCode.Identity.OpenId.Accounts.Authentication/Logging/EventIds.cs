// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Accounts.Authentication.Logging;

/// <summary>
/// Defines the reserved logging event IDs for the <c>NCode.Identity.OpenId.Accounts.Authentication</c> package.
/// </summary>
/// <remarks>
/// This package reserves the <c>40000</c>–<c>40999</c> band per the logging conventions. Values are append-only: never
/// renumber or reuse a shipped identifier. Each constant is named exactly as the <c>Log</c> method it identifies.
/// </remarks>
internal static class EventIds
{
    /// <summary>
    /// The first identifier of the package's band.
    /// </summary>
    private const int Base = 40000;

    /// <summary>
    /// Identifies the error that the mail about a changed second factor could not be queued.
    /// </summary>
    public const int SecondFactorNoticeFailed = Base + 1;

    /// <summary>
    /// Identifies the error that the limit on authenticators could not be enforced after a confirmation.
    /// </summary>
    public const int AuthenticatorLimitCheckFailed = Base + 2;

    /// <summary>
    /// Identifies the warning that the result of a second-factor code could not be saved.
    /// </summary>
    public const int SecondFactorCodeNotSaved = Base + 3;

    /// <summary>
    /// Identifies the warning that the record of a pending enrollment could not be read.
    /// </summary>
    public const int PendingEnrollmentNotRead = Base + 4;

    /// <summary>
    /// Identifies the warning that the record of a mailed code could not be read.
    /// </summary>
    public const int EmailCodeNotRead = Base + 5;

    /// <summary>
    /// Identifies the error that the mail about removed second factors could not be queued.
    /// </summary>
    public const int SecondFactorsRemovedNoticeFailed = Base + 6;
}
