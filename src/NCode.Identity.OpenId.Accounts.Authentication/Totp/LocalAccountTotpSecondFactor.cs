// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using Microsoft.Extensions.Logging;
using NCode.Buffers;
using NCode.Identity.Json;
using NCode.Identity.OpenId.Accounts.Authentication.Logging;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Accounts.Stores;
using NCode.Identity.OpenId.Authentication.Auditing;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.OpenId.Accounts.Authentication.Totp;

/// <summary>
/// Provides the local-account implementation of the <see cref="IInteractiveSecondFactor"/> seam for the
/// <see cref="SecondFactorKinds.Totp"/> kind, backed by the configured <see cref="ILocalAccountCredentialStore"/>. It
/// judges a code against each authenticator of the account that isn't suspended, accepts each time step once and audits
/// each code it accepts or refuses. A wrong code counts one more consecutive failure of each authenticator it was
/// judged against, and an authenticator that reaches the limit is suspended. That limit is beside the one the surface
/// applies to every attempt of an account before it calls this kind. A code whose result loses each save to other
/// requests is logged and refused as unavailable, with no audit record.
/// </summary>
// See ADR-1566 and ADR-1567.
internal sealed class LocalAccountTotpSecondFactor(
    IStoreManagerFactory storeManagerFactory,
    LocalAccountSignedInAccountFinder signedInAccountFinder,
    IPersistedPayloadSerializer payloadSerializer,
    IAuditEventRecorder auditEventRecorder,
    TimeProvider timeProvider,
    ILogger<LocalAccountTotpSecondFactor> logger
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
    /// Gets the clock that judges a code and dates its use.
    /// </summary>
    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <summary>
    /// Gets the logger of the codes whose result could not be saved.
    /// </summary>
    private ILogger<LocalAccountTotpSecondFactor> Logger { get; } = logger;

    /// <inheritdoc />
    public string Kind => SecondFactorKinds.Totp;

    /// <inheritdoc />
    public int Order => 2;

    /// <inheritdoc />
    public bool RequiresScript => false;

    /// <inheritdoc />
    public bool IsStandalone => true;

    /// <inheritdoc />
    public bool RaisesAuthenticationContext => true;

    /// <summary>
    /// Gets the <c>amr</c> values that a completed TOTP second factor reports. The array is shared and never mutated.
    /// </summary>
    private static string[] OtpAuthenticationMethods { get; } =
    [
        OpenIdProtocol.AuthenticationMethods.OneTimePassword,
        OpenIdProtocol.AuthenticationMethods.MultiFactorAuthentication,
    ];

    /// <inheritdoc />
    public IReadOnlyList<string> AuthenticationMethods => OtpAuthenticationMethods;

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
        connection.Settings.GetValue(OpenIdSettingKeys.TotpEnabled);

    /// <inheritdoc />
    public string GetDisplayName(InteractiveLocale locale) =>
        locale.Messages.AuthenticatorAppOption;

    /// <inheritdoc />
    public async ValueTask<InteractiveSecondFactorState> GetStateAsync(
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken
    )
    {
        // An authenticator of a kind that is off is kept, and counts as not held until the kind is on again.
        if (!IsEnabled(connection))
        {
            return InteractiveSecondFactorState.None;
        }

        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var found = await FindAuthenticatorsAsync(
            storeManager,
            openIdContext,
            principal,
            cancellationToken
        );
        if (found is not { Authenticators: { Count: > 0 } authenticators })
        {
            return InteractiveSecondFactorState.None;
        }

        var canComplete = false;
        foreach (var authenticator in authenticators)
            canComplete |= !LocalAccountCredentialLimits.IsSuspended(authenticator);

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

        // The app needs no challenge, so the flow has no state and the kind stands for its handle.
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
        if (judged is not { Account: var account, SubjectId: var subjectId, Error: var error })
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
            AuditCredentialFactors.Totp
        );
        return InteractiveSecondFactorCompleteResult.Accepted(OtpAuthenticationMethods);
    }

    /// <summary>
    /// Judges a code in a unit of work of its own and saves what it changes.
    /// </summary>
    /// <param name="openIdContext">The context of the request.</param>
    /// <param name="principal">The principal of the end user.</param>
    /// <param name="response">The code the end user presents.</param>
    /// <param name="isLastAttempt">Whether no other attempt follows a save that loses to another request.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The account, the identifier of its subject and the error code of a refused code, which is <see
    /// langword="null"/> when the code is accepted, or <see langword="null"/> when there is nothing to audit: the end
    /// user has no account that holds credentials, or the save of the last attempt lost to another request.</returns>
    private async ValueTask<(
        PersistedLocalAccount Account,
        string SubjectId,
        string? Error
    )?> JudgeOnceOrDefaultAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal principal,
        Secret<char> response,
        bool isLastAttempt,
        CancellationToken cancellationToken
    )
    {
        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var found = await FindAuthenticatorsAsync(
            storeManager,
            openIdContext,
            principal,
            cancellationToken
        );
        if (found is not { Account: var account, Store: var store } located)
        {
            return null;
        }

        var subjectId = openIdContext.GetSubjectId(principal);
        ArgumentException.ThrowIfNullOrEmpty(subjectId);

        var (judgedCount, isAccepted) = await JudgeAsync(
            store,
            located.Authenticators,
            response,
            cancellationToken
        );
        if (judgedCount == 0)
        {
            return (account, subjectId, InteractiveSecondFactorErrors.Unavailable);
        }

        try
        {
            // One conditional write spends the time step or counts the failure, before what the code allows, so two
            // requests that present one code never both succeed. A failure is counted even when the client disconnects.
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

        return (account, subjectId, isAccepted ? null : InteractiveSecondFactorErrors.InvalidCode);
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
            AuditCredentialFactors.Totp,
            error,
            CancellationToken.None
        );
        return InteractiveSecondFactorCompleteResult.Refused(error);
    }

    /// <summary>
    /// Finds the enabled local account of the end user and the authenticators it holds.
    /// </summary>
    /// <param name="storeManager">The unit of work that reads the account.</param>
    /// <param name="openIdContext">The context of the request.</param>
    /// <param name="principal">The principal of the end user.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The account, the store that holds its credentials and its authenticators, or <see langword="null"/>
    /// when there is no such account or its store holds no credentials.</returns>
    private async ValueTask<(
        PersistedLocalAccount Account,
        ILocalAccountCredentialStore Store,
        IReadOnlyList<PersistedLocalAccountCredential> Authenticators
    )?> FindAuthenticatorsAsync(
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
        return (account, store, credentials.OfKind(Kind));
    }

    /// <summary>
    /// Judges a code against each authenticator that isn't suspended and stages what it changes: the spent time step
    /// and the last use of the authenticator it belongs to, or one more failure of each it was judged against.
    /// </summary>
    /// <param name="store">The store that holds the authenticators.</param>
    /// <param name="authenticators">The authenticators of the account.</param>
    /// <param name="response">The code the end user presented.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The number of authenticators the code was judged against and whether one accepts it.</returns>
    private async ValueTask<(int JudgedCount, bool IsAccepted)> JudgeAsync(
        ILocalAccountCredentialStore store,
        IReadOnlyList<PersistedLocalAccountCredential> authenticators,
        Secret<char> response,
        CancellationToken cancellationToken
    )
    {
        var now = TimeProvider.GetUtcNow();
        var judged = new List<PersistedLocalAccountCredential>(authenticators.Count);
        foreach (var authenticator in authenticators)
        {
            if (LocalAccountCredentialLimits.IsSuspended(authenticator))
                continue;

            using var secretBuffer = BufferFactory.CreateContiguousBufferWriter(isSensitive: true);
            var isRevealed = await store.RevealSecretAsync(
                authenticator.LocalAccountId,
                authenticator.CredentialId,
                secretBuffer,
                cancellationToken
            );
            if (!isRevealed)
                continue;

            judged.Add(authenticator);

            var jsonOptions = TotpJsonContext.Default.Options;
            var data = PayloadSerializer.Deserialize<TotpCredentialData>(
                authenticator.Data,
                jsonOptions
            );
            var responseChars = response.Reveal();
            if (!TotpCodes.TryParse(responseChars, data.Digits, out var code))
                continue;

            if (TotpCodes.FindStep(data, secretBuffer.WrittenSpan, code, now) is not { } step)
                continue;

            var spent = data with { LastAcceptedStep = step };
            authenticator.Data = PayloadSerializer.Serialize(spent, jsonOptions);
            authenticator.LastUsedWhen = now;
            authenticator.FailureCount = 0;
            await store.UpdateAsync(authenticator, cancellationToken);
            return (judged.Count, true);
        }

        // A failure is counted even when the client disconnects.
        foreach (var authenticator in judged)
        {
            authenticator.FailureCount++;
            await store.UpdateAsync(authenticator, CancellationToken.None);
        }

        return (judged.Count, false);
    }
}
