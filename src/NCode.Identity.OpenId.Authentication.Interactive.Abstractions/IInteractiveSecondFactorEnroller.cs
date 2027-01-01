// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Buffers;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// Enrolls credentials of a second-factor kind for the end user. Each kind that an end user enrolls registers one
/// implementation beside its <see cref="IInteractiveSecondFactor"/>. The surface asks for a recent proof of the end
/// user before it calls <see cref="BeginAsync"/> and <see cref="ConfirmAsync"/>.
/// </summary>
// See ADR-1566.
[PublicAPI]
public interface IInteractiveSecondFactorEnroller
{
    /// <summary>
    /// Gets the name of the kind, which is the <see cref="IInteractiveSecondFactor.Kind"/> of a registered kind.
    /// </summary>
    string Kind { get; }

    /// <summary>
    /// Gets a value indicating whether the kind needs script in the browser to enroll.
    /// </summary>
    bool RequiresScript { get; }

    /// <summary>
    /// Gets the number of characters the name of a credential has at most. The enrollment page limits its field to it,
    /// and <see cref="ConfirmAsync"/> refuses a longer name with
    /// <see cref="InteractiveSecondFactorErrors.InvalidName"/>.
    /// </summary>
    int MaxNameLength { get; }

    /// <summary>
    /// Gets the name of the kind in the language of a locale, such as "Authenticator app": the security page offers and
    /// lists the kind by it, and it names a credential whose end user gives it no name.
    /// </summary>
    /// <param name="locale">The <see cref="InteractiveLocale"/> whose messages word the name.</param>
    /// <returns>The name of the kind.</returns>
    string GetDisplayName(InteractiveLocale locale);

    /// <summary>
    /// Determines whether the end user can enroll another credential of the kind now.
    /// </summary>
    /// <param name="context">The <see cref="InteractiveSecondFactorEnrollmentContext"/> of the request.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns><see langword="true"/> when the kind is on, the account can hold credentials and holds fewer than the
    /// kind allows; otherwise, <see langword="false"/>.</returns>
    ValueTask<bool> CanEnrollAsync(
        InteractiveSecondFactorEnrollmentContext context,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Begins an enrollment, which stays pending until <see cref="ConfirmAsync"/> confirms it or it expires. The
    /// account holds no credential of it while it is pending.
    /// </summary>
    /// <param name="context">The <see cref="InteractiveSecondFactorEnrollmentContext"/> of the request.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>The <see cref="InteractiveSecondFactorEnrollmentResult"/> that carries the handle of the pending
    /// enrollment, or the error code that refused it.</returns>
    ValueTask<InteractiveSecondFactorEnrollmentResult> BeginAsync(
        InteractiveSecondFactorEnrollmentContext context,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Gets what the end user sets the credential up with while the enrollment is pending.
    /// </summary>
    /// <param name="context">The <see cref="InteractiveSecondFactorEnrollmentContext"/> of the request.</param>
    /// <param name="enrollmentId">The handle that <see cref="BeginAsync"/> reported.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>The <see cref="InteractiveSecondFactorSetup"/>, which the caller disposes, or <see langword="null"/>
    /// when the enrollment ended, expired or belongs to another account or session.</returns>
    ValueTask<InteractiveSecondFactorSetup?> GetSetupOrDefaultAsync(
        InteractiveSecondFactorEnrollmentContext context,
        string enrollmentId,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Confirms a pending enrollment with the response of the end user and stores the credential.
    /// </summary>
    /// <param name="context">The <see cref="InteractiveSecondFactorEnrollmentContext"/> of the request.</param>
    /// <param name="enrollmentId">The handle that <see cref="BeginAsync"/> reported.</param>
    /// <param name="response">The response of the end user, such as a current code. The caller owns and disposes
    /// it.</param>
    /// <param name="name">The name the end user gives the credential.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>The <see cref="InteractiveSecondFactorEnrollmentResult"/> that carries the identifier of the stored
    /// credential, or the error code that refused it.</returns>
    ValueTask<InteractiveSecondFactorEnrollmentResult> ConfirmAsync(
        InteractiveSecondFactorEnrollmentContext context,
        string enrollmentId,
        Secret<char> response,
        string name,
        CancellationToken cancellationToken
    );
}
