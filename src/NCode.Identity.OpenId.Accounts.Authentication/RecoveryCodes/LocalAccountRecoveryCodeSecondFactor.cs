// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using Microsoft.Extensions.Logging;
using NCode.Buffers;
using NCode.Identity.Json;
using NCode.Identity.OpenId.Accounts.Authentication.Logging;
using NCode.Identity.OpenId.Accounts.Authentication.SecondFactorNotices;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Accounts.Stores;
using NCode.Identity.OpenId.Authentication.Auditing;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.OpenId.Accounts.Authentication.RecoveryCodes;

/// <summary>
/// Provides the local-account implementation of the <see cref="IInteractiveSecondFactor"/> seam for the
/// <see cref="SecondFactorKinds.RecoveryCode"/> kind, backed by the configured
/// <see cref="ILocalAccountCredentialStore"/>. It spends each code of the account's set once, in one conditional write
/// that reads the set again, and audits each code it accepts or refuses. A wrong code counts one more consecutive
/// failure of the set, and a set that reaches the limit is suspended. That limit is beside the one the surface applies
/// to every attempt of an account before it calls this kind. A code whose result loses each save to other requests is
/// logged and refused as unavailable, with no audit record.
/// </summary>
// See ADR-1566 and ADR-1567.
internal sealed class LocalAccountRecoveryCodeSecondFactor(
    IStoreManagerFactory storeManagerFactory,
    LocalAccountSignedInAccountFinder signedInAccountFinder,
    IPersistedPayloadSerializer payloadSerializer,
    IAuditEventRecorder auditEventRecorder,
    LocalAccountSecondFactorNotifier notifier,
    TimeProvider timeProvider,
    ILogger<LocalAccountRecoveryCodeSecondFactor> logger
) : IInteractiveSecondFactor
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
    /// Gets the serializer of the data of a credential.
    /// </summary>
    private IPersistedPayloadSerializer PayloadSerializer { get; } = payloadSerializer;

    /// <summary>
    /// Gets the recorder of the audit events.
    /// </summary>
    private IAuditEventRecorder AuditEventRecorder { get; } = auditEventRecorder;

    /// <summary>
    /// Gets the notifier that mails the account when a code of its set is spent.
    /// </summary>
    private LocalAccountSecondFactorNotifier Notifier { get; } = notifier;

    /// <summary>
    /// Gets the clock that dates the use of a code.
    /// </summary>
    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <summary>
    /// Gets the logger of the codes whose result could not be saved.
    /// </summary>
    private ILogger<LocalAccountRecoveryCodeSecondFactor> Logger { get; } = logger;

    /// <inheritdoc />
    public string Kind => SecondFactorKinds.RecoveryCode;

    /// <inheritdoc />
    public int Order => 4;

    /// <inheritdoc />
    public bool RequiresScript => false;

    /// <inheritdoc />
    public bool IsStandalone => false;

    /// <inheritdoc />
    public bool RaisesAuthenticationContext => true;

    /// <summary>
    /// Gets the authentication methods a recovery code proves, shared by every result and never mutated.
    /// </summary>
    private static string[] RecoveryCodeAuthenticationMethods { get; } =
    [
        OpenIdProtocol.AuthenticationMethods.OneTimePassword,
        OpenIdProtocol.AuthenticationMethods.MultiFactorAuthentication,
    ];

    /// <inheritdoc />
    public IReadOnlyList<string> AuthenticationMethods => RecoveryCodeAuthenticationMethods;

    /// <inheritdoc />
    public ValueTask<string?> GetScriptOptionsOrDefaultAsync(
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        ClaimsPrincipal principal,
        string flowId,
        CancellationToken cancellationToken
    ) => ValueTask.FromResult<string?>(null);

    /// <inheritdoc />
    public bool IsEnabled(ResolvedConnection connection) =>
        connection.Settings.GetValue(OpenIdSettingKeys.RecoveryCodesEnabled);

    /// <inheritdoc />
    public string GetDisplayName(InteractiveLocale locale) => locale.Messages.RecoveryCodeOption;

    /// <inheritdoc />
    public async ValueTask<InteractiveSecondFactorState> GetStateAsync(
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken
    )
    {
        // A set of a kind that is off is kept, and counts as not held until the kind is on again.
        if (!IsEnabled(connection))
        {
            return InteractiveSecondFactorState.None;
        }

        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var found = await FindSetAsync(storeManager, openIdContext, principal, cancellationToken);
        if (found is not { Set: { } set } || ReadHashes(set).Count == 0)
        {
            return InteractiveSecondFactorState.None;
        }

        var canComplete = !LocalAccountCredentialLimits.IsSuspended(set);
        return InteractiveSecondFactorState.Create(holdsCredential: true, canComplete);
    }

    /// <inheritdoc />
    public async ValueTask<InteractiveSecondFactorBeginResult> BeginAsync(
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        ClaimsPrincipal principal,
        InteractiveLocale locale,
        CancellationToken cancellationToken
    )
    {
        var state = await GetStateAsync(openIdContext, connection, principal, cancellationToken);

        // A code needs no challenge, so the flow has no state and the kind stands for its handle.
        return state.CanComplete
            ? InteractiveSecondFactorBeginResult.Accepted(Kind, isDelivered: false)
            : InteractiveSecondFactorBeginResult.Refused(InteractiveSecondFactorErrors.Unavailable);
    }

    /// <inheritdoc />
    public async ValueTask<InteractiveSecondFactorCompleteResult> CompleteAsync(
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        ClaimsPrincipal principal,
        string flowId,
        Secret<char> response,
        CancellationToken cancellationToken
    )
    {
        if (!IsEnabled(connection))
        {
            return InteractiveSecondFactorCompleteResult.Refused(
                InteractiveSecondFactorErrors.Unavailable
            );
        }

        var judged = await LocalAccountCredentialSaves.RunAsync(
            static (state, isLastAttempt, token) =>
                state.Factor.JudgeOnceOrDefaultAsync(
                    state.openIdContext,
                    state.principal,
                    state.response,
                    isLastAttempt,
                    token
                ),
            (Factor: this, openIdContext, principal, response),
            cancellationToken
        );
        if (
            judged
            is not {
                Account: var account,
                SubjectId: var subjectId,
                Error: var error,
                RemainingCodes: var remainingCodes,
            }
        )
        {
            return InteractiveSecondFactorCompleteResult.Refused(
                InteractiveSecondFactorErrors.Unavailable
            );
        }

        if (error is not null)
        {
            return await RefuseAsync(openIdContext, subjectId, account, error);
        }

        await AuditEventRecorder.RecordSecondFactorVerifiedAsync(
            openIdContext,
            subjectId,
            account.LocalAccountId,
            Kind
        );
        await Notifier.NotifyRecoveryCodeUsedAsync(openIdContext, account, remainingCodes);
        return InteractiveSecondFactorCompleteResult.Accepted(RecoveryCodeAuthenticationMethods);
    }

    /// <summary>
    /// Judges a code in a unit of work of its own and saves what it changes.
    /// </summary>
    /// <param name="openIdContext">The context of the request.</param>
    /// <param name="principal">The principal of the end user.</param>
    /// <param name="response">The code the end user presents.</param>
    /// <param name="isLastAttempt">Whether no other attempt follows a save that loses to another request.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The account, the identifier of its subject, the error code of a refused code, which is <see
    /// langword="null"/> when the code is accepted, and the count of codes the set holds after a spent code, or <see
    /// langword="null"/> when there is nothing to audit: the end user has no account that holds credentials, or the
    /// save of the last attempt lost to another request.</returns>
    private async ValueTask<(
        PersistedLocalAccount Account,
        string SubjectId,
        string? Error,
        int RemainingCodes
    )?> JudgeOnceOrDefaultAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal principal,
        Secret<char> response,
        bool isLastAttempt,
        CancellationToken cancellationToken
    )
    {
        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var found = await FindSetAsync(storeManager, openIdContext, principal, cancellationToken);
        if (found is not { Account: var account, Store: var store } located)
        {
            return null;
        }

        var subjectId = openIdContext.GetSubjectId(principal);
        ArgumentException.ThrowIfNullOrEmpty(subjectId);

        if (located.Set is not { } set || LocalAccountCredentialLimits.IsSuspended(set))
        {
            return (account, subjectId, InteractiveSecondFactorErrors.Unavailable, 0);
        }

        var remainingCodes = await JudgeAsync(store, set, response, cancellationToken);
        var isAccepted = remainingCodes >= 0;

        try
        {
            // One conditional write spends the code or counts the failure, before what the code allows, so two requests
            // that present one code never both succeed. A failure is counted even when the client disconnects.
            var saveToken = isAccepted ? cancellationToken : CancellationToken.None;
            await storeManager.SaveChangesAsync(saveToken);
        }
        catch (StoreConcurrencyException exception) when (isLastAttempt)
        {
            // Nothing was saved, so the code is neither accepted nor wrong, and no failed factor is audited. The
            // surface counted the attempt before the code was judged. The exception ends here, so the end user can
            // enter another code instead of losing the sign-in to an error.
            // See ADR-1566 and ADR-1567.
            Logger.SecondFactorCodeNotSaved(exception, account.TenantId, account.LocalAccountId);
            return null;
        }

        return (
            account,
            subjectId,
            isAccepted ? null : InteractiveSecondFactorErrors.InvalidCode,
            Math.Max(remainingCodes, 0)
        );
    }

    /// <summary>
    /// Audits that a code was refused and returns the refusal.
    /// </summary>
    /// <param name="openIdContext">The context of the request.</param>
    /// <param name="subjectId">The identifier of the subject that presented the code.</param>
    /// <param name="account">The account the code was presented for.</param>
    /// <param name="error">The error code of the refusal.</param>
    /// <returns>The refusal.</returns>
    [SuppressMessage(
        "Design",
        "NCID0003",
        Justification = "A refused code is audited even when the client disconnects, so no caller can pass a token that drops it (ADR-1351)."
    )]
    private async ValueTask<InteractiveSecondFactorCompleteResult> RefuseAsync(
        OpenIdContext openIdContext,
        string subjectId,
        PersistedLocalAccount account,
        string error
    )
    {
        await AuditEventRecorder.RecordSecondFactorFailedAsync(
            openIdContext,
            subjectId,
            account.LocalAccountId,
            Kind,
            error,
            CancellationToken.None
        );
        return InteractiveSecondFactorCompleteResult.Refused(error);
    }

    /// <summary>
    /// Finds the enabled local account of the end user and the set of recovery codes it holds.
    /// </summary>
    /// <param name="storeManager">The unit of work that reads the account.</param>
    /// <param name="openIdContext">The context of the request.</param>
    /// <param name="principal">The principal of the end user.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The account, the store that holds its credentials and its set, which is <see langword="null"/> when it
    /// holds none, or <see langword="null"/> when there is no such account or its store holds no credentials.</returns>
    private async ValueTask<(
        PersistedLocalAccount Account,
        ILocalAccountCredentialStore Store,
        PersistedLocalAccountCredential? Set
    )?> FindSetAsync(
        IStoreManager storeManager,
        OpenIdContext openIdContext,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken
    )
    {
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
        var sets = credentials.OfKind(Kind);
        return (account, store, sets.Count > 0 ? sets[0] : null);
    }

    /// <summary>
    /// Reads the hashes of the codes of a set that are unused.
    /// </summary>
    /// <param name="set">The set of recovery codes.</param>
    /// <returns>The hashes.</returns>
    private IReadOnlyList<string> ReadHashes(PersistedLocalAccountCredential set) =>
        ReadData(set).Hashes;

    /// <summary>
    /// Reads the data of a set, which holds the hashes of its unused codes and the members this version doesn't know.
    /// </summary>
    /// <param name="set">The set of recovery codes.</param>
    /// <returns>The data.</returns>
    private RecoveryCodeData ReadData(PersistedLocalAccountCredential set) =>
        PayloadSerializer.Deserialize<RecoveryCodeData>(
            set.Data,
            RecoveryCodeJsonContext.Default.Options
        );

    /// <summary>
    /// Judges a code against the set and stages what it changes: the spent code, the last use of the set and the
    /// clearing of its failures, or one more failure of the set.
    /// </summary>
    /// <param name="store">The store that holds the set.</param>
    /// <param name="set">The set of recovery codes, which isn't suspended.</param>
    /// <param name="response">The code the end user presented.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The count of codes the set holds after the presented code is spent, or -1 when the set did not hold the
    /// code.</returns>
    private async ValueTask<int> JudgeAsync(
        ILocalAccountCredentialStore store,
        PersistedLocalAccountCredential set,
        Secret<char> response,
        CancellationToken cancellationToken
    )
    {
        var data = ReadData(set);
        var hashes = data.Hashes;
        var presented = response.Reveal();
        var index = RecoveryCodeSets.IndexOf(hashes, presented);
        if (index < 0)
        {
            // A failure is counted even when the client disconnects.
            set.FailureCount++;
            await store.UpdateAsync(set, CancellationToken.None);
            return -1;
        }

        var remaining = new List<string>(hashes);
        remaining.RemoveAt(index);
        var spent = data with { Hashes = remaining };
        set.Data = PayloadSerializer.Serialize(spent, RecoveryCodeJsonContext.Default.Options);
        set.LastUsedWhen = TimeProvider.GetUtcNow();
        set.FailureCount = 0;
        await store.UpdateAsync(set, cancellationToken);
        return remaining.Count;
    }
}
