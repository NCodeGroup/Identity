// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using NCode.Identity.OpenId.Contexts;

namespace NCode.Identity.OpenId.Accounts.Authentication.Enrollments;

/// <summary>
/// Keeps the second-factor enrollments that wait for their confirmation, so an account holds no unconfirmed credential
/// and an enrollment nobody confirms leaves nothing behind.
/// </summary>
// See ADR-1566.
internal interface IPendingEnrollments
{
    /// <summary>
    /// Stores the secret of a new enrollment until it is taken, runs out of attempts or expires.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> of the request, whose tenant holds the
    /// enrollment.</param>
    /// <param name="owner">Who the enrollment belongs to.</param>
    /// <param name="secret">The secret of the enrollment.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The 256-bit handle of the enrollment.</returns>
    ValueTask<string> CreateAsync(
        OpenIdContext openIdContext,
        PendingEnrollmentOwner owner,
        ReadOnlyMemory<byte> secret,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Writes the secret of a pending enrollment.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> of the request, whose tenant holds the
    /// enrollment.</param>
    /// <param name="owner">Who the enrollment belongs to.</param>
    /// <param name="enrollmentId">The handle of the enrollment.</param>
    /// <param name="destination">The writer that receives the secret.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns><see langword="true"/> when the secret is written, or <see langword="false"/> when the owner has no
    /// such pending enrollment.</returns>
    ValueTask<bool> TryRevealAsync(
        OpenIdContext openIdContext,
        PendingEnrollmentOwner owner,
        string enrollmentId,
        IBufferWriter<byte> destination,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Counts one more response against a pending enrollment before the caller judges it, so concurrent guesses can't
    /// outrun the limit.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> of the request, whose tenant holds the
    /// enrollment.</param>
    /// <param name="owner">Who the enrollment belongs to.</param>
    /// <param name="enrollmentId">The handle of the enrollment.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The number of responses the enrollment still takes after this one, which is <c>0</c> for the last one
    /// it takes and which the caller still judges, or <see langword="null"/> when this response isn't counted, because
    /// the owner has no such pending enrollment or earlier responses used up its attempts.</returns>
    ValueTask<int?> CountAttemptAsync(
        OpenIdContext openIdContext,
        PendingEnrollmentOwner owner,
        string enrollmentId,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Ends a pending enrollment, which one caller alone does.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> of the request, whose tenant holds the
    /// enrollment.</param>
    /// <param name="owner">Who the enrollment belongs to.</param>
    /// <param name="enrollmentId">The handle of the enrollment.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns><see langword="true"/> when this call ended the enrollment.</returns>
    ValueTask<bool> TakeAsync(
        OpenIdContext openIdContext,
        PendingEnrollmentOwner owner,
        string enrollmentId,
        CancellationToken cancellationToken
    );
}
