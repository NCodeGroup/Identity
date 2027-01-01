// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Accounts.Authentication.Totp;

/// <summary>
/// Represents the data a TOTP credential is stored with, which holds no secret: the parameters its codes are computed
/// with and the time step it accepted last.
/// </summary>
// See ADR-1567.
internal sealed record TotpCredentialData
{
    /// <summary>
    /// The number of digits of a code that <see cref="CreateEnrolled"/> gives a credential.
    /// </summary>
    public const int EnrolledDigits = 6;

    /// <summary>
    /// The number of seconds of a time step that <see cref="CreateEnrolled"/> gives a credential.
    /// </summary>
    public const int EnrolledPeriod = 30;

    /// <summary>
    /// Creates the data of a credential that is enrolled with the parameters authenticator apps use.
    /// </summary>
    /// <param name="lastAcceptedStep">The time step of the code that confirmed the enrollment.</param>
    /// <returns>The data of the credential.</returns>
    public static TotpCredentialData CreateEnrolled(long lastAcceptedStep) =>
        new()
        {
            Algorithm = TotpAlgorithms.Sha1,
            Digits = EnrolledDigits,
            Period = EnrolledPeriod,
            LastAcceptedStep = lastAcceptedStep,
        };

    /// <summary>
    /// Gets the name of the HMAC algorithm, one of the <see cref="TotpAlgorithms"/>.
    /// </summary>
    public required string Algorithm { get; init; }

    /// <summary>
    /// Gets the number of digits of a code.
    /// </summary>
    public required int Digits { get; init; }

    /// <summary>
    /// Gets the number of seconds of a time step.
    /// </summary>
    public required int Period { get; init; }

    /// <summary>
    /// Gets the last time step that was accepted; only a later one is accepted.
    /// </summary>
    public required long LastAcceptedStep { get; init; }
}
