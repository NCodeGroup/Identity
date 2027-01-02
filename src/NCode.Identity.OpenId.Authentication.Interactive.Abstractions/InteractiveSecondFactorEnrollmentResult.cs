// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;
using NCode.Buffers;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// Describes the outcome of a step of an enrollment: the enrollment is pending, its credential is stored, or the step
/// is refused with the error code the page shows.
/// </summary>
// See ADR-1566.
[PublicAPI]
public sealed class InteractiveSecondFactorEnrollmentResult
{
    /// <summary>
    /// Creates the result for an enrollment that waits for its confirmation.
    /// </summary>
    /// <param name="enrollmentId">The handle of the pending enrollment.</param>
    /// <returns>The <see cref="InteractiveSecondFactorEnrollmentResult"/> that carries the handle.</returns>
    public static InteractiveSecondFactorEnrollmentResult Pending(string enrollmentId)
    {
        ArgumentException.ThrowIfNullOrEmpty(enrollmentId);
        return new InteractiveSecondFactorEnrollmentResult(enrollmentId, null, null, null);
    }

    /// <summary>
    /// Creates the result for an enrollment whose credential is stored.
    /// </summary>
    /// <param name="credentialId">The identifier of the stored credential.</param>
    /// <returns>The <see cref="InteractiveSecondFactorEnrollmentResult"/> that carries the identifier.</returns>
    public static InteractiveSecondFactorEnrollmentResult Enrolled(string credentialId)
    {
        ArgumentException.ThrowIfNullOrEmpty(credentialId);
        return new InteractiveSecondFactorEnrollmentResult(null, credentialId, null, null);
    }

    /// <summary>
    /// Creates the result for an enrollment whose credential is stored and whose issued codes the page shows once.
    /// </summary>
    /// <param name="credentialId">The identifier of the stored credential.</param>
    /// <param name="codes">The issued codes, one per line. The caller disposes it.</param>
    /// <returns>
    /// The <see cref="InteractiveSecondFactorEnrollmentResult"/> that carries the identifier and the codes.
    /// </returns>
    public static InteractiveSecondFactorEnrollmentResult Issued(
        string credentialId,
        Secret<char> codes
    )
    {
        ArgumentException.ThrowIfNullOrEmpty(credentialId);
        ArgumentNullException.ThrowIfNull(codes);
        return new InteractiveSecondFactorEnrollmentResult(null, credentialId, null, codes);
    }

    /// <summary>
    /// Creates the result for a step that the kind refuses.
    /// </summary>
    /// <param name="error">
    /// The code that names the reason, one of the <see cref="InteractiveSecondFactorErrors"/> or a code of the kind.
    /// </param>
    /// <returns>The <see cref="InteractiveSecondFactorEnrollmentResult"/> that carries the error code.</returns>
    public static InteractiveSecondFactorEnrollmentResult Refused(string error)
    {
        ArgumentException.ThrowIfNullOrEmpty(error);
        return new InteractiveSecondFactorEnrollmentResult(null, null, error, null);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="InteractiveSecondFactorEnrollmentResult"/> class. Each factory
    /// passes exactly one of the three values, and the issued codes only with the credential identifier, and leaves the
    /// others <see langword="null"/>.
    /// </summary>
    /// <param name="enrollmentId">The handle of the pending enrollment, or <see langword="null"/>.</param>
    /// <param name="credentialId">The identifier of the stored credential, or <see langword="null"/>.</param>
    /// <param name="error">The code that names the reason, or <see langword="null"/> when it is accepted.</param>
    /// <param name="issuedCodes">The codes shown once, or <see langword="null"/>.</param>
    private InteractiveSecondFactorEnrollmentResult(
        string? enrollmentId,
        string? credentialId,
        string? error,
        Secret<char>? issuedCodes
    )
    {
        EnrollmentId = enrollmentId;
        CredentialId = credentialId;
        Error = error;
        IssuedCodes = issuedCodes;
    }

    /// <summary>
    /// Gets the handle of the pending enrollment, or <see langword="null"/> when none is pending.
    /// </summary>
    public string? EnrollmentId { get; }

    /// <summary>
    /// Gets the identifier of the stored credential, or <see langword="null"/> when none is stored.
    /// </summary>
    public string? CredentialId { get; }

    /// <summary>
    /// Gets the code that names the reason the step is refused, or <see langword="null"/> when it is accepted.
    /// </summary>
    public string? Error { get; }

    /// <summary>
    /// Gets the codes a set's begin step shows once, one per line, or <see langword="null"/> when none are issued. The
    /// caller disposes it.
    /// </summary>
    public Secret<char>? IssuedCodes { get; }

    /// <summary>
    /// Gets a value indicating whether the step is accepted.
    /// </summary>
    [MemberNotNullWhen(false, nameof(Error))]
    public bool IsAccepted => Error is null;
}
