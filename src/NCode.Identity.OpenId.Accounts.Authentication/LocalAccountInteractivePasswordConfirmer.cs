// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using NCode.Buffers;
using NCode.Identity.OpenId.Accounts.Stores;
using NCode.Identity.OpenId.Authentication.Auditing;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.OpenId.Accounts.Authentication;

/// <summary>
/// Provides the local-account implementation of the <see cref="IInteractivePasswordConfirmer"/> seam, backed by the
/// configured <see cref="ILocalAccountStore"/>. It resolves the signed-in end user's single enabled local account,
/// verifies the password under the limit on failed attempts and audits each outcome as a
/// <c>subject.reauthentication</c> event that carries no password. An end user without exactly one enabled local
/// account has no password to confirm.
/// </summary>
// See ADR-1566.
internal sealed class LocalAccountInteractivePasswordConfirmer(
    IStoreManagerFactory storeManagerFactory,
    LocalAccountSignedInAccountFinder signedInAccountFinder,
    LocalAccountCurrentPasswordVerifier currentPasswordVerifier,
    IAuditEventRecorder auditEventRecorder
) : IInteractivePasswordConfirmer
{
    /// <summary>
    /// Gets the factory of the units of work that read and change the accounts.
    /// </summary>
    private IStoreManagerFactory StoreManagerFactory { get; } = storeManagerFactory;

    /// <summary>
    /// Gets the finder of the local account behind the signed-in end user.
    /// </summary>
    private LocalAccountSignedInAccountFinder SignedInAccountFinder { get; } =
        signedInAccountFinder;

    /// <summary>
    /// Gets the verifier of the password the end user presents.
    /// </summary>
    private LocalAccountCurrentPasswordVerifier CurrentPasswordVerifier { get; } =
        currentPasswordVerifier;

    /// <summary>
    /// Gets the recorder of the audit events.
    /// </summary>
    private IAuditEventRecorder AuditEventRecorder { get; } = auditEventRecorder;

    /// <inheritdoc />
    public async ValueTask<bool> ConfirmPasswordAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal principal,
        Secret<char> password,
        CancellationToken cancellationToken
    )
    {
        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);

        var found = await SignedInAccountFinder.FindAsync(
            storeManager,
            openIdContext,
            principal,
            cancellationToken
        );
        if (found is not { Account: { IsEnabled: true } account, Connection: var connection })
        {
            return false;
        }

        var subjectId = openIdContext.GetSubjectId(principal);
        ArgumentException.ThrowIfNullOrEmpty(subjectId);

        var isConfirmed = await CurrentPasswordVerifier.VerifyAsync(
            storeManager,
            openIdContext,
            connection,
            account,
            password,
            cancellationToken
        );
        if (!isConfirmed)
        {
            // A refused password is audited even when the client disconnects.
            await AuditEventRecorder.RecordReauthenticationFailedAsync(
                openIdContext,
                subjectId,
                account.LocalAccountId,
                DefaultAuthenticatePasswordGrantHandler.InvalidCredentialsErrorCode,
                CancellationToken.None
            );
            return false;
        }

        // Persist a transparent rehash-on-verify, when one occurred.
        await storeManager.SaveChangesAsync(cancellationToken);

        await AuditEventRecorder.RecordReauthenticatedAsync(
            openIdContext,
            subjectId,
            account.LocalAccountId
        );
        return true;
    }
}
