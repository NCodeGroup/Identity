// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using NCode.Identity.OpenId.Accounts.Authentication.SecondFactorNotices;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Accounts.Stores;
using NCode.Identity.OpenId.Authentication.Auditing;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.OpenId.Accounts.Authentication;

/// <summary>
/// Provides the local-account implementation of the <see cref="IInteractiveSecondFactorManager"/> seam, backed by the
/// configured <see cref="ILocalAccountCredentialStore"/>. It lists the credentials of the signed-in end user's single
/// enabled local account, tells whether the account's store can hold any, and removes one, which it audits and mails
/// the account's address about.
/// </summary>
// See ADR-1566.
internal sealed class LocalAccountInteractiveSecondFactorManager(
    IStoreManagerFactory storeManagerFactory,
    LocalAccountSignedInAccountFinder signedInAccountFinder,
    IEnumerable<IInteractiveSecondFactorEnroller> enrollers,
    LocalAccountSecondFactorNotifier notifier,
    IAuditEventRecorder auditEventRecorder,
    IEnumerable<ILocalAccountCredentialDescriber> describers,
    LocalAccountCredentialStandIns standIns
) : IInteractiveSecondFactorManager
{
    /// <summary>
    /// Gets the finder of the credentials that only stand in for an authenticator.
    /// </summary>
    private LocalAccountCredentialStandIns StandIns { get; } = standIns;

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
    /// Gets the registered enrollers, which name the kinds of the credentials.
    /// </summary>
    private IReadOnlyList<IInteractiveSecondFactorEnroller> Enrollers { get; } = [.. enrollers];

    /// <summary>
    /// Gets the notifier that mails the account about a changed second factor.
    /// </summary>
    private LocalAccountSecondFactorNotifier Notifier { get; } = notifier;

    /// <summary>
    /// Gets the recorder of the audit events.
    /// </summary>
    private IAuditEventRecorder AuditEventRecorder { get; } = auditEventRecorder;

    /// <summary>
    /// Gets the registered describers of the stored credentials, by the kind they describe.
    /// </summary>
    private Dictionary<string, ILocalAccountCredentialDescriber> Describers { get; } =
        IndexDescribers(describers);

    /// <summary>
    /// Indexes the describers by kind.
    /// </summary>
    /// <param name="describers">The registered describers.</param>
    /// <returns>The describers by the kind they describe.</returns>
    /// <exception cref="InvalidOperationException">Two describers describe the same kind.</exception>
    private static Dictionary<string, ILocalAccountCredentialDescriber> IndexDescribers(
        IEnumerable<ILocalAccountCredentialDescriber> describers
    )
    {
        var lookup = new Dictionary<string, ILocalAccountCredentialDescriber>(
            StringComparer.Ordinal
        );
        foreach (var describer in describers)
        {
            if (!lookup.TryAdd(describer.Kind, describer))
            {
                throw new InvalidOperationException(
                    $"The second-factor kind '{describer.Kind}' has two credential describers."
                );
            }
        }

        return lookup;
    }

    /// <summary>
    /// Gets the name of a kind in the language of a locale.
    /// </summary>
    /// <param name="kind">The kind.</param>
    /// <param name="locale">The locale.</param>
    /// <returns>The name its enroller gives the kind, or the kind itself when no enroller is registered for
    /// it.</returns>
    private string GetKindName(string kind, InteractiveLocale locale)
    {
        foreach (var enroller in Enrollers)
        {
            if (string.Equals(enroller.Kind, kind, StringComparison.Ordinal))
                return enroller.GetDisplayName(locale);
        }

        return kind;
    }

    /// <inheritdoc />
    public async ValueTask<bool> CanHoldAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken
    )
    {
        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var found = await SignedInAccountFinder.FindCredentialHolderAsync(
            storeManager,
            openIdContext,
            principal,
            cancellationToken
        );
        return found is not null;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<InteractiveSecondFactorCredential>?> ListOrDefaultAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken
    )
    {
        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var found = await SignedInAccountFinder.FindCredentialHolderAsync(
            storeManager,
            openIdContext,
            principal,
            cancellationToken
        );
        if (found is not { Account: var account, Store: var store })
        {
            return null;
        }

        var credentials = await store.GetByAccountAsync(account.LocalAccountId, cancellationToken);
        var listed = new List<InteractiveSecondFactorCredential>(credentials.Count);
        foreach (var credential in credentials)
        {
            var isSuspended = LocalAccountCredentialLimits.IsSuspended(credential);
            var state = Describers.TryGetValue(credential.Kind, out var describer)
                ? describer.Describe(openIdContext, credential)
                : LocalAccountCredentialState.None;

            var item = new InteractiveSecondFactorCredential
            {
                CredentialId = credential.CredentialId,
                Kind = credential.Kind,
                Name = credential.Name,
                CreatedWhen = credential.CreatedWhen,
                LastUsedWhen = credential.LastUsedWhen,
                IsSuspended = isSuspended,
                IsRegisteredElsewhere = state.IsRegisteredElsewhere,
                RemainingCodes = state.RemainingCodes,
            };
            listed.Add(item);
        }

        return listed;
    }

    /// <summary>
    /// Removes one of the end user's credentials in a unit of work of its own.
    /// </summary>
    /// <param name="openIdContext">The context of the request.</param>
    /// <param name="principal">The principal of the end user.</param>
    /// <param name="credentialId">The identifier of the credential.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The account, the identifier of its subject, the removed credential and the sets of recovery codes that
    /// went with it, or <see langword="null"/> when the end user holds no such credential.</returns>
    private async ValueTask<(
        PersistedLocalAccount Account,
        string SubjectId,
        PersistedLocalAccountCredential Credential,
        IReadOnlyList<PersistedLocalAccountCredential> Orphaned
    )?> RemoveOnceOrDefaultAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal principal,
        string credentialId,
        CancellationToken cancellationToken
    )
    {
        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var found = await SignedInAccountFinder.FindCredentialHolderAsync(
            storeManager,
            openIdContext,
            principal,
            cancellationToken
        );
        if (found is not { Account: var account, Store: var store })
        {
            return null;
        }

        // The identifier is read before the change, so a missing one stops the removal, never its audit record.
        var subjectId = openIdContext.GetSubjectId(principal);
        ArgumentException.ThrowIfNullOrEmpty(subjectId);

        var credentials = await store.GetByAccountAsync(account.LocalAccountId, cancellationToken);
        var target = credentials.FindOrDefault(credentialId);
        if (target is null)
        {
            return null;
        }

        await store.RemoveAsync(target, cancellationToken);

        // A credential that only stands in for an authenticator goes with the last one. See ADR-1566 decision 14.
        var others = new List<PersistedLocalAccountCredential>(credentials.Count);
        foreach (var credential in credentials)
        {
            if (!ReferenceEquals(credential, target))
                others.Add(credential);
        }

        var orphaned = StandIns.FindOrphaned(others);
        foreach (var credential in orphaned)
        {
            await store.RemoveAsync(credential, cancellationToken);
        }

        await storeManager.SaveChangesAsync(cancellationToken);
        return (account, subjectId, target, orphaned);
    }

    /// <summary>
    /// Renames one of the end user's credentials in a unit of work of its own.
    /// </summary>
    /// <param name="openIdContext">The context of the request.</param>
    /// <param name="principal">The principal of the end user.</param>
    /// <param name="credentialId">The identifier of the credential.</param>
    /// <param name="name">The new name of the credential.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The account, the identifier of its subject and the renamed credential, or <see langword="null"/> when
    /// the end user holds no such credential.</returns>
    private async ValueTask<(
        PersistedLocalAccount Account,
        string SubjectId,
        PersistedLocalAccountCredential Credential
    )?> RenameOnceOrDefaultAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal principal,
        string credentialId,
        string name,
        CancellationToken cancellationToken
    )
    {
        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var found = await SignedInAccountFinder.FindCredentialHolderAsync(
            storeManager,
            openIdContext,
            principal,
            cancellationToken
        );
        if (found is not { Account: var account, Store: var store })
        {
            return null;
        }

        // The identifier is read before the change, so a missing one stops the rename, never its audit record.
        var subjectId = openIdContext.GetSubjectId(principal);
        ArgumentException.ThrowIfNullOrEmpty(subjectId);

        var credentials = await store.GetByAccountAsync(account.LocalAccountId, cancellationToken);
        var target = credentials.FindOrDefault(credentialId);
        if (target is null)
        {
            return null;
        }

        target.Name = name;
        await store.UpdateAsync(target, cancellationToken);
        await storeManager.SaveChangesAsync(cancellationToken);
        return (account, subjectId, target);
    }

    /// <inheritdoc />
    public async ValueTask<bool> RenameAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal principal,
        string credentialId,
        string name,
        CancellationToken cancellationToken
    )
    {
        var renamed = await LocalAccountCredentialSaves.RunAsync(
            static (state, _, token) =>
                state.Manager.RenameOnceOrDefaultAsync(
                    state.openIdContext,
                    state.principal,
                    state.credentialId,
                    state.name,
                    token
                ),
            (Manager: this, openIdContext, principal, credentialId, name),
            cancellationToken
        );
        if (
            renamed
            is not { Account: var account, SubjectId: var subjectId, Credential: var credential }
        )
        {
            return false;
        }

        await AuditEventRecorder.RecordSecondFactorRenamedAsync(
            openIdContext,
            subjectId,
            account.LocalAccountId,
            credential.Kind,
            credential.CredentialId
        );
        return true;
    }

    /// <inheritdoc />
    public async ValueTask<bool> RemoveAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal principal,
        string credentialId,
        InteractiveLocale locale,
        CancellationToken cancellationToken
    )
    {
        var removed = await LocalAccountCredentialSaves.RunAsync(
            static (state, _, token) =>
                state.Manager.RemoveOnceOrDefaultAsync(
                    state.openIdContext,
                    state.principal,
                    state.credentialId,
                    token
                ),
            (Manager: this, openIdContext, principal, credentialId),
            cancellationToken
        );
        if (
            removed
            is not {
                Account: var account,
                SubjectId: var subjectId,
                Credential: var credential,
                Orphaned: var orphaned,
            }
        )
        {
            return false;
        }

        await AuditEventRecorder.RecordSecondFactorRemovedAsync(
            openIdContext,
            subjectId,
            account.LocalAccountId,
            credential.Kind,
            credential.CredentialId
        );
        foreach (var codes in orphaned)
        {
            await AuditEventRecorder.RecordSecondFactorRemovedAsync(
                openIdContext,
                subjectId,
                account.LocalAccountId,
                codes.Kind,
                codes.CredentialId
            );
        }

        var kindName = GetKindName(credential.Kind, locale);
        await Notifier.NotifyRemovedAsync(openIdContext, account, locale, kindName);
        return true;
    }
}
