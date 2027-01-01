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
/// enabled local account and removes one, which it audits and mails the account's address about.
/// </summary>
// See ADR-1566.
internal sealed class LocalAccountInteractiveSecondFactorManager(
    IStoreManagerFactory storeManagerFactory,
    LocalAccountSignedInAccountFinder signedInAccountFinder,
    LocalAccountStoreCatalog localAccountStoreCatalog,
    IEnumerable<IInteractiveSecondFactorEnroller> enrollers,
    LocalAccountSecondFactorNotifier notifier,
    IAuditEventRecorder auditEventRecorder
) : IInteractiveSecondFactorManager
{
    /// <summary>
    /// The number of times a removal is tried again after another request changed the credential at the same time.
    /// </summary>
    private const int MaxRounds = 5;

    private IStoreManagerFactory StoreManagerFactory { get; } = storeManagerFactory;
    private LocalAccountSignedInAccountFinder SignedInAccountFinder { get; } =
        signedInAccountFinder;
    private LocalAccountStoreCatalog LocalAccountStoreCatalog { get; } = localAccountStoreCatalog;
    private IReadOnlyList<IInteractiveSecondFactorEnroller> Enrollers { get; } = [.. enrollers];
    private LocalAccountSecondFactorNotifier Notifier { get; } = notifier;
    private IAuditEventRecorder AuditEventRecorder { get; } = auditEventRecorder;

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

    /// <summary>
    /// Finds the enabled local account of the end user and the store that holds its credentials.
    /// </summary>
    /// <param name="storeManager">The unit of work that reads the account.</param>
    /// <param name="openIdContext">The context of the request.</param>
    /// <param name="principal">The principal of the end user.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The account and its credential store, or <see langword="null"/> when there is no such account or its
    /// store holds no credentials.</returns>
    private async ValueTask<(
        PersistedLocalAccount Account,
        ILocalAccountCredentialStore Store
    )?> FindAccountAsync(
        IStoreManager storeManager,
        OpenIdContext openIdContext,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken
    )
    {
        var found = await SignedInAccountFinder.FindAsync(
            storeManager,
            openIdContext,
            principal,
            cancellationToken
        );
        if (found is not { Account: { IsEnabled: true } account, Connection: var connection })
        {
            return null;
        }

        var store = LocalAccountStoreCatalog.GetCredentialStoreOrDefault(
            storeManager,
            connection.Connection
        );
        return store is null ? null : (account, store);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<InteractiveSecondFactorCredential>?> ListOrDefaultAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken
    )
    {
        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var found = await FindAccountAsync(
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
            var isSuspended =
                credential.FailureCount >= LocalAccountCredentialLimits.SuspendedFailureCount;
            var item = new InteractiveSecondFactorCredential
            {
                CredentialId = credential.CredentialId,
                Kind = credential.Kind,
                Name = credential.Name,
                CreatedWhen = credential.CreatedWhen,
                LastUsedWhen = credential.LastUsedWhen,
                IsSuspended = isSuspended,
            };
            listed.Add(item);
        }

        return listed;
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
        for (var round = 1; ; round++)
        {
            await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
            var found = await FindAccountAsync(
                storeManager,
                openIdContext,
                principal,
                cancellationToken
            );
            if (found is not { Account: var account, Store: var store })
            {
                return false;
            }

            var credentials = await store.GetByAccountAsync(
                account.LocalAccountId,
                cancellationToken
            );
            PersistedLocalAccountCredential? target = null;
            foreach (var credential in credentials)
            {
                if (string.Equals(credential.CredentialId, credentialId, StringComparison.Ordinal))
                    target = credential;
            }

            if (target is null)
            {
                return false;
            }

            try
            {
                await store.RemoveAsync(target, cancellationToken);
                await storeManager.SaveChangesAsync(cancellationToken);
            }
            catch (StoreConcurrencyException) when (round < MaxRounds)
            {
                // Another request used or removed the credential, so it is read again.
                continue;
            }

            var subjectId = openIdContext.GetSubjectId(principal);
            ArgumentException.ThrowIfNullOrEmpty(subjectId);
            await AuditEventRecorder.RecordSecondFactorRemovedAsync(
                openIdContext,
                subjectId,
                account.LocalAccountId,
                target.Kind,
                target.CredentialId
            );
            var kindName = GetKindName(target.Kind, locale);
            await Notifier.NotifyRemovedAsync(openIdContext, account, locale, kindName);
            return true;
        }
    }
}
