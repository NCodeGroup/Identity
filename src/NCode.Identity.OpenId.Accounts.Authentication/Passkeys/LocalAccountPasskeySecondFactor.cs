// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using NCode.Buffers;
using NCode.Identity.Json;
using NCode.Identity.OpenId.Accounts.Authentication.Enrollments;
using NCode.Identity.OpenId.Accounts.Authentication.Logging;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Accounts.Stores;
using NCode.Identity.OpenId.Authentication.Auditing;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.WebAuthn;

namespace NCode.Identity.OpenId.Accounts.Authentication.Passkeys;

/// <summary>
/// Provides the local-account implementation of the <see cref="IInteractiveSecondFactor"/> seam for the
/// <see cref="SecondFactorKinds.Passkey"/> kind, backed by the configured <see cref="ILocalAccountCredentialStore"/>.
/// The challenge of an assertion waits in a pending enrollment, and the authenticator's response to it is verified
/// against each passkey of the account that belongs to the tenant's relying party and isn't suspended. A response
/// spends its challenge, a refused response counts one more consecutive failure of the passkey it named, and a passkey
/// whose signature counter doesn't advance is refused. A response whose result loses each save to other requests is
/// logged and refused as unavailable, with no audit record.
/// </summary>
// See ADR-1566 and ADR-1568.
internal sealed class LocalAccountPasskeySecondFactor(
    IStoreManagerFactory storeManagerFactory,
    LocalAccountSignedInAccountFinder signedInAccountFinder,
    IPendingEnrollments pendingEnrollments,
    IWebAuthnCeremonies webAuthnCeremonies,
    IPersistedPayloadSerializer payloadSerializer,
    IAuditEventRecorder auditEventRecorder,
    TimeProvider timeProvider,
    ILogger<LocalAccountPasskeySecondFactor> logger
) : IInteractiveSecondFactor
{
    /// <summary>
    /// The kind of the pending enrollments that hold the challenge of an assertion.
    /// </summary>
    internal const string AssertionOwnerKind = "passkey.assertion";

    /// <summary>
    /// The number of random bytes of an assertion's challenge.
    /// </summary>
    internal const int ChallengeLength = 32;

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
    /// Gets the pending enrollments that hold the challenges of the assertions.
    /// </summary>
    private IPendingEnrollments PendingEnrollments { get; } = pendingEnrollments;

    /// <summary>
    /// Gets the ceremonies that create the options of an assertion and verify its response.
    /// </summary>
    private IWebAuthnCeremonies WebAuthnCeremonies { get; } = webAuthnCeremonies;

    /// <summary>
    /// Gets the serializer of the data of a credential.
    /// </summary>
    private IPersistedPayloadSerializer PayloadSerializer { get; } = payloadSerializer;

    /// <summary>
    /// Gets the recorder of the audit events.
    /// </summary>
    private IAuditEventRecorder AuditEventRecorder { get; } = auditEventRecorder;

    /// <summary>
    /// Gets the clock that dates the use of a passkey.
    /// </summary>
    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <summary>
    /// Gets the logger of the responses whose result could not be saved.
    /// </summary>
    private ILogger<LocalAccountPasskeySecondFactor> Logger { get; } = logger;

    /// <inheritdoc />
    public string Kind => SecondFactorKinds.Passkey;

    /// <inheritdoc />
    public int Order => 1;

    /// <inheritdoc />
    public bool RequiresScript => true;

    /// <inheritdoc />
    public bool IsStandalone => true;

    /// <inheritdoc />
    public bool RaisesAuthenticationContext => true;

    /// <summary>
    /// Gets the amr values a passkey proves, shared and never mutated.
    /// </summary>
    private static string[] PasskeyAuthenticationMethods { get; } =
    [
        OpenIdProtocol.AuthenticationMethods.ProofOfPossession,
        OpenIdProtocol.AuthenticationMethods.UserPresenceTest,
        OpenIdProtocol.AuthenticationMethods.MultiFactorAuthentication,
    ];

    /// <inheritdoc />
    public IReadOnlyList<string> AuthenticationMethods => PasskeyAuthenticationMethods;

    /// <inheritdoc />
    public bool IsEnabled(ResolvedConnection connection) =>
        connection.Settings.GetValue(OpenIdSettingKeys.PasskeyEnabled);

    /// <inheritdoc />
    public string GetDisplayName(InteractiveLocale locale) => locale.Messages.PasskeyOption;

    /// <inheritdoc />
    public async ValueTask<InteractiveSecondFactorState> GetStateAsync(
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken
    )
    {
        // A passkey of a kind that is off is kept, and counts as not held until the kind is on again.
        if (!IsEnabled(connection))
        {
            return InteractiveSecondFactorState.None;
        }

        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var found = await FindPasskeysAsync(
            storeManager,
            openIdContext,
            principal,
            cancellationToken
        );
        if (found is not { Passkeys: { Count: > 0 } passkeys })
        {
            return InteractiveSecondFactorState.None;
        }

        var canComplete = false;
        foreach (var passkey in passkeys)
            canComplete |= !LocalAccountCredentialLimits.IsSuspended(passkey.Credential);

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
        if (!IsEnabled(connection))
        {
            return InteractiveSecondFactorBeginResult.Refused(
                InteractiveSecondFactorErrors.Unavailable
            );
        }

        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var found = await FindPasskeysAsync(
            storeManager,
            openIdContext,
            principal,
            cancellationToken
        );
        if (
            found is not { Account: var account, Passkeys: var passkeys }
            || !passkeys.Any(x => !LocalAccountCredentialLimits.IsSuspended(x.Credential))
        )
        {
            return InteractiveSecondFactorBeginResult.Refused(
                InteractiveSecondFactorErrors.Unavailable
            );
        }

        using var challengeOwner = BufferFactory.RentRandom(
            ChallengeLength,
            isSensitive: false,
            out Memory<byte> challenge
        );
        var owner = CreateOwner(openIdContext, principal, account);
        var handle = await PendingEnrollments.CreateAsync(
            openIdContext,
            owner,
            challenge,
            cancellationToken
        );
        return InteractiveSecondFactorBeginResult.Accepted(handle, isDelivered: false);
    }

    /// <inheritdoc />
    public async ValueTask<string?> GetScriptOptionsOrDefaultAsync(
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        ClaimsPrincipal principal,
        string flowId,
        CancellationToken cancellationToken
    )
    {
        if (!IsEnabled(connection))
        {
            return null;
        }

        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var found = await FindPasskeysAsync(
            storeManager,
            openIdContext,
            principal,
            cancellationToken
        );
        if (found is not { Account: var account, Passkeys: var passkeys })
        {
            return null;
        }

        using var challengeBuffer = BufferFactory.CreateContiguousBufferWriter(isSensitive: false);
        var owner = CreateOwner(openIdContext, principal, account);
        var isRevealed = await PendingEnrollments.TryRevealAsync(
            openIdContext,
            owner,
            flowId,
            challengeBuffer,
            cancellationToken
        );
        if (!isRevealed)
        {
            return null;
        }

        var allowed = new List<WebAuthnCredentialDescriptor>(passkeys.Count);
        foreach (var passkey in passkeys)
        {
            var descriptor = new WebAuthnCredentialDescriptor
            {
                Id = DecodeCredentialId(passkey.Data),
                Transports = passkey.Data.Transports,
            };
            allowed.Add(descriptor);
        }

        if (!PasskeyRelyingParties.TryCreate(openIdContext, out var relyingParty))
        {
            return null;
        }

        var request = new WebAuthnAuthenticationOptionsRequest
        {
            RelyingPartyId = relyingParty.Id,
            Challenge = challengeBuffer.WrittenMemory,
            AllowCredentials = allowed,
        };
        return WebAuthnCeremonies.CreateAuthenticationOptions(request);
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
        if (
            !IsEnabled(connection)
            || !PasskeyRelyingParties.TryCreate(openIdContext, out var relyingParty)
        )
        {
            return InteractiveSecondFactorCompleteResult.Refused(
                InteractiveSecondFactorErrors.Unavailable
            );
        }

        PersistedLocalAccount account;
        await using (var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken))
        {
            var found = await FindPasskeysAsync(
                storeManager,
                openIdContext,
                principal,
                cancellationToken
            );
            if (found is not { Account: var foundAccount })
            {
                return InteractiveSecondFactorCompleteResult.Refused(
                    InteractiveSecondFactorErrors.Unavailable
                );
            }

            account = foundAccount;
        }

        var subjectId = openIdContext.GetSubjectId(principal);
        ArgumentException.ThrowIfNullOrEmpty(subjectId);

        using var challengeBuffer = BufferFactory.CreateContiguousBufferWriter(isSensitive: false);
        var owner = CreateOwner(openIdContext, principal, account);
        var isRevealed = await PendingEnrollments.TryRevealAsync(
            openIdContext,
            owner,
            flowId,
            challengeBuffer,
            cancellationToken
        );
        if (!isRevealed)
        {
            return InteractiveSecondFactorCompleteResult.Refused(
                InteractiveSecondFactorErrors.InvalidPasskey
            );
        }

        // Any response, right or wrong, spends the challenge before it is judged (ADR-1568 decision 8), so a challenge
        // answers once.
        var isTaken = await PendingEnrollments.TakeAsync(
            openIdContext,
            owner,
            flowId,
            cancellationToken
        );
        if (!isTaken)
        {
            return InteractiveSecondFactorCompleteResult.Refused(
                InteractiveSecondFactorErrors.InvalidPasskey
            );
        }

        // A WebAuthn response is public key material, not a secret (ADR-1568 decision 13), so its text is read as a
        // string for the JSON reader.
        var responseText = response.Reveal().ToString();
        var judged = await LocalAccountCredentialSaves.RunAsync(
            static (state, isLastAttempt, token) =>
                state.Factor.JudgeOnceAsync(
                    state.openIdContext,
                    state.principal,
                    state.relyingParty,
                    state.challenge,
                    state.responseText,
                    isLastAttempt,
                    token
                ),
            (
                Factor: this,
                openIdContext,
                principal,
                relyingParty,
                challenge: challengeBuffer.WrittenMemory,
                responseText
            ),
            cancellationToken
        );
        var (isJudged, error) = judged;
        if (!isJudged)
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
        return InteractiveSecondFactorCompleteResult.Accepted(PasskeyAuthenticationMethods);
    }

    /// <summary>
    /// Creates the owner of the pending enrollment that holds the challenge of an assertion.
    /// </summary>
    /// <param name="openIdContext">The context of the request.</param>
    /// <param name="principal">The principal of the end user.</param>
    /// <param name="account">The account that signs in.</param>
    /// <returns>The owner.</returns>
    private static PendingEnrollmentOwner CreateOwner(
        OpenIdContext openIdContext,
        ClaimsPrincipal principal,
        PersistedLocalAccount account
    )
    {
        var subjectId = openIdContext.GetSubjectId(principal);
        ArgumentException.ThrowIfNullOrEmpty(subjectId);
        return new PendingEnrollmentOwner(AssertionOwnerKind, account.LocalAccountId, subjectId);
    }

    /// <summary>
    /// Decodes the identifier of a passkey.
    /// </summary>
    /// <param name="data">The data of the passkey.</param>
    /// <returns>The identifier.</returns>
    private static byte[] DecodeCredentialId(PasskeyCredentialData data) =>
        BinaryTextEncoding.DecodeToArray(data.CredentialId, BinaryTextFormat.Base64UrlStrict);

    /// <summary>
    /// Reads the identifier of the credential a response names.
    /// </summary>
    /// <param name="response">The response of the authenticator as JSON.</param>
    /// <returns>The identifier as text, or <see langword="null"/> when the response names none.</returns>
    private static string? ReadCredentialIdOrDefault(string response)
    {
        try
        {
            var root = JsonElement.Parse(response);
            return root.TryGetProperty("rawId", out var rawId) ? rawId.GetString() : null;
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Judges a response in a unit of work of its own and saves what it changes.
    /// </summary>
    /// <param name="openIdContext">The context of the request.</param>
    /// <param name="principal">The principal of the end user.</param>
    /// <param name="relyingParty">The relying party of the tenant.</param>
    /// <param name="challenge">The challenge of the assertion.</param>
    /// <param name="response">The response of the authenticator as JSON.</param>
    /// <param name="isLastAttempt">Whether no other attempt follows a save that loses to another request.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>Whether the response was judged and the error code of a refused response, which is <see
    /// langword="null"/> when the response is accepted. The response isn't judged when there is nothing to audit: the
    /// end user has no account that holds passkeys, or the save of the last attempt lost to another request.</returns>
    private async ValueTask<(bool IsJudged, string? Error)> JudgeOnceAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal principal,
        WebAuthnRelyingParty relyingParty,
        ReadOnlyMemory<byte> challenge,
        string response,
        bool isLastAttempt,
        CancellationToken cancellationToken
    )
    {
        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var found = await FindPasskeysAsync(
            storeManager,
            openIdContext,
            principal,
            cancellationToken
        );
        if (found is not { Account: var account, Store: var store, Passkeys: var passkeys })
        {
            return (false, null);
        }

        var allowed = new List<WebAuthnStoredCredential>(passkeys.Count);
        var candidates = new List<(
            PersistedLocalAccountCredential Credential,
            PasskeyCredentialData Data
        )>(passkeys.Count);
        foreach (var passkey in passkeys)
        {
            if (LocalAccountCredentialLimits.IsSuspended(passkey.Credential))
                continue;

            candidates.Add(passkey);
            var stored = new WebAuthnStoredCredential
            {
                Id = DecodeCredentialId(passkey.Data),
                PublicKey = BinaryTextEncoding.DecodeToArray(
                    passkey.Data.PublicKey,
                    BinaryTextFormat.Base64UrlStrict
                ),
                SignCount = passkey.Data.SignCount,
                IsBackupEligible = passkey.Data.IsBackupEligible,
            };
            allowed.Add(stored);
        }

        if (allowed.Count == 0)
        {
            return (true, InteractiveSecondFactorErrors.Unavailable);
        }

        var userHandle = PasskeyRelyingParties.CreateUserId(
            account.TenantId,
            account.ConnectionId,
            account.LocalAccountId
        );
        var request = new WebAuthnAuthenticationVerificationRequest
        {
            RelyingParty = relyingParty,
            Challenge = challenge,
            Response = response,
            UserHandle = userHandle,
            AllowedCredentials = allowed,
        };
        var result = WebAuthnCeremonies.VerifyAuthentication(request);

        var now = TimeProvider.GetUtcNow();
        var namedId = result.IsVerified
            ? BinaryTextEncoding.EncodeToString(
                result.Credential.Id.Span,
                BinaryTextFormat.Base64UrlStrict
            )
            : ReadCredentialIdOrDefault(response);
        var matched = candidates.FirstOrDefault(x =>
            string.Equals(x.Data.CredentialId, namedId, StringComparison.Ordinal)
        );

        string? error = null;
        if (!result.IsVerified)
        {
            error = string.Equals(
                result.Error,
                WebAuthnErrors.SignatureCounterNotAdvanced,
                StringComparison.Ordinal
            )
                ? InteractiveSecondFactorErrors.SignatureCounterNotAdvanced
                : InteractiveSecondFactorErrors.InvalidPasskey;
            if (matched.Credential is null)
            {
                return (true, error);
            }

            // A failure is counted even when the client disconnects.
            matched.Credential.FailureCount++;
            await store.UpdateAsync(matched.Credential, CancellationToken.None);
        }
        else
        {
            var asserted = result.Credential;
            var updated = matched.Data with
            {
                SignCount = asserted.SignCount,
                IsBackedUp = asserted.IsBackedUp,
                IsUserVerified = matched.Data.IsUserVerified || asserted.IsUserVerified,
            };
            matched.Credential.Data = PayloadSerializer.Serialize(
                updated,
                PasskeyJsonContext.Default.Options
            );
            matched.Credential.LastUsedWhen = now;
            matched.Credential.FailureCount = 0;
            await store.UpdateAsync(matched.Credential, cancellationToken);
        }

        try
        {
            // One conditional write saves the counter or the failure, so two requests that present one response never
            // both succeed. A failure is saved even when the client disconnects.
            var saveToken = result.IsVerified ? cancellationToken : CancellationToken.None;
            await storeManager.SaveChangesAsync(saveToken);
        }
        catch (StoreConcurrencyException exception) when (isLastAttempt)
        {
            // Nothing was saved, so the response is neither accepted nor wrong, and no failed factor is audited.
            // See ADR-1566 and ADR-1568.
            Logger.SecondFactorCodeNotSaved(exception, account.TenantId, account.LocalAccountId);
            return (false, null);
        }

        return (true, error);
    }

    /// <summary>
    /// Audits that a response was refused and returns the refusal.
    /// </summary>
    /// <param name="openIdContext">The context of the request.</param>
    /// <param name="subjectId">The identifier of the subject that presented the response.</param>
    /// <param name="account">The account the response was presented for.</param>
    /// <param name="error">The error code of the refusal.</param>
    /// <returns>The refusal.</returns>
    [SuppressMessage(
        "Design",
        "NCID0003",
        Justification = "A refused response is audited even when the client disconnects, so no caller can pass a token that drops it (ADR-1351)."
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
    /// Finds the enabled local account of the end user and the passkeys it holds that belong to the tenant's relying
    /// party.
    /// </summary>
    /// <param name="storeManager">The unit of work that reads the account.</param>
    /// <param name="openIdContext">The context of the request.</param>
    /// <param name="principal">The principal of the end user.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The account, the store that holds its credentials and its usable passkeys with their data, or <see
    /// langword="null"/> when there is no such account or its store holds no credentials.</returns>
    private async ValueTask<(
        PersistedLocalAccount Account,
        ILocalAccountCredentialStore Store,
        List<(PersistedLocalAccountCredential Credential, PasskeyCredentialData Data)> Passkeys
    )?> FindPasskeysAsync(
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

        var passkeys = new List<(PersistedLocalAccountCredential, PasskeyCredentialData)>();
        if (!PasskeyRelyingParties.TryCreate(openIdContext, out var relyingParty))
        {
            return (account, store, passkeys);
        }

        var credentials = await store.GetByAccountAsync(account.LocalAccountId, cancellationToken);
        foreach (var credential in credentials.OfKind(Kind))
        {
            var data = PayloadSerializer.Deserialize<PasskeyCredentialData>(
                credential.Data,
                PasskeyJsonContext.Default.Options
            );
            if (string.Equals(data.RelyingPartyId, relyingParty.Id, StringComparison.Ordinal))
                passkeys.Add((credential, data));
        }

        return (account, store, passkeys);
    }
}
