// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using NCode.Buffers;
using NCode.Identity.Cryptography;
using NCode.Identity.Json;
using NCode.Identity.OpenId.Accounts.Authentication.Enrollments;
using NCode.Identity.OpenId.Accounts.Authentication.Logging;
using NCode.Identity.OpenId.Accounts.Authentication.SecondFactorNotices;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Accounts.Stores;
using NCode.Identity.OpenId.Authentication.Auditing;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Persistence;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.OpenId.Accounts.Authentication.Totp;

/// <summary>
/// Provides the local-account implementation of the <see cref="IInteractiveSecondFactorEnroller"/> seam for the
/// <see cref="SecondFactorKinds.Totp"/> kind, backed by the configured <see cref="ILocalAccountCredentialStore"/>. The
/// secret waits in a pending enrollment and is shown only while it is pending, and the account holds the authenticator
/// once a current code of it confirms the enrollment. It audits each stored authenticator and mails the account's
/// address about it.
/// </summary>
// See ADR-1566 and ADR-1567.
internal sealed class LocalAccountTotpEnroller(
    IStoreManagerFactory storeManagerFactory,
    LocalAccountSignedInAccountFinder signedInAccountFinder,
    IPendingEnrollments pendingEnrollments,
    ICryptoService cryptoService,
    IPersistedPayloadSerializer payloadSerializer,
    LocalAccountSecondFactorNotifier notifier,
    IAuditEventRecorder auditEventRecorder,
    TimeProvider timeProvider,
    ILogger<LocalAccountTotpEnroller> logger
) : IInteractiveSecondFactorEnroller
{
    /// <summary>
    /// The number of authenticators an account holds at most.
    /// </summary>
    internal const int MaxAuthenticators = 5;

    /// <summary>
    /// The number of random bytes of a secret, which are 160 bits.
    /// </summary>
    internal const int SecretLength = 20;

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
    /// Gets the enrollments that wait for their confirmation.
    /// </summary>
    private IPendingEnrollments PendingEnrollments { get; } = pendingEnrollments;

    /// <summary>
    /// Gets the service that generates the identifier of a stored authenticator.
    /// </summary>
    private ICryptoService CryptoService { get; } = cryptoService;

    /// <summary>
    /// Gets the serializer of the data of a credential.
    /// </summary>
    private IPersistedPayloadSerializer PayloadSerializer { get; } = payloadSerializer;

    /// <summary>
    /// Gets the notifier that mails the account about a changed second factor.
    /// </summary>
    private LocalAccountSecondFactorNotifier Notifier { get; } = notifier;

    /// <summary>
    /// Gets the recorder of the audit events.
    /// </summary>
    private IAuditEventRecorder AuditEventRecorder { get; } = auditEventRecorder;

    /// <summary>
    /// Gets the clock that dates a stored authenticator and judges its code.
    /// </summary>
    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <summary>
    /// Gets the logger of the failures that follow a stored authenticator.
    /// </summary>
    private ILogger<LocalAccountTotpEnroller> Logger { get; } = logger;

    /// <inheritdoc />
    public string Kind => SecondFactorKinds.Totp;

    /// <inheritdoc />
    public bool RequiresScript => false;

    /// <inheritdoc />
    public int MaxNameLength => AccountMaxLengths.CredentialName;

    /// <inheritdoc />
    public string GetDisplayName(InteractiveLocale locale) => locale.Messages.AuthenticatorAppName;

    /// <summary>
    /// Normalizes the name the end user gives an authenticator.
    /// </summary>
    /// <param name="name">The name as the end user typed it.</param>
    /// <returns>The name without the white space around it, or <see langword="null"/> when it is empty, too long or
    /// holds a control character.</returns>
    private string? NormalizeNameOrDefault(string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length is 0 || trimmed.Length > MaxNameLength)
            return null;

        foreach (var character in trimmed)
        {
            if (char.IsControl(character))
                return null;
        }

        return trimmed;
    }

    /// <summary>
    /// Creates the owner of the request's pending enrollments.
    /// </summary>
    /// <param name="context">The context of the request.</param>
    /// <param name="account">The account that enrolls.</param>
    /// <returns>The owner.</returns>
    private PendingEnrollmentOwner CreateOwner(
        InteractiveSecondFactorEnrollmentContext context,
        PersistedLocalAccount account
    ) => new(Kind, account.LocalAccountId, context.BindingId);

    /// <summary>
    /// Finds the enabled local account of the end user and the store that holds its credentials.
    /// </summary>
    /// <param name="storeManager">The unit of work that reads the account.</param>
    /// <param name="context">The context of the request.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The account and its credential store, or <see langword="null"/> when the kind is off, there is no such
    /// account or its store holds no credentials.</returns>
    private async ValueTask<(
        PersistedLocalAccount Account,
        ILocalAccountCredentialStore Store
    )?> FindAccountAsync(
        IStoreManager storeManager,
        InteractiveSecondFactorEnrollmentContext context,
        CancellationToken cancellationToken
    )
    {
        if (!context.Connection.Settings.GetValue(OpenIdSettingKeys.TotpEnabled))
        {
            return null;
        }

        return await SignedInAccountFinder.FindCredentialHolderAsync(
            storeManager,
            context.OpenIdContext,
            context.Principal,
            cancellationToken
        );
    }

    /// <summary>
    /// Determines whether an account holds as many authenticators as it can. A suspended one still counts.
    /// </summary>
    /// <param name="store">The store that holds the credentials.</param>
    /// <param name="account">The account.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns><see langword="true"/> when the account can hold no further authenticator.</returns>
    private static async ValueTask<bool> IsFullAsync(
        ILocalAccountCredentialStore store,
        PersistedLocalAccount account,
        CancellationToken cancellationToken
    )
    {
        var credentials = await store.GetByAccountAsync(account.LocalAccountId, cancellationToken);
        return CountAuthenticators(credentials) >= MaxAuthenticators;
    }

    /// <summary>
    /// Counts the authenticators among the credentials of an account.
    /// </summary>
    /// <param name="credentials">The credentials of the account.</param>
    /// <returns>The number of authenticators.</returns>
    private static int CountAuthenticators(IEnumerable<PersistedLocalAccountCredential> credentials)
    {
        var count = 0;
        foreach (var credential in credentials)
        {
            if (LocalAccountTotpSecondFactor.IsAuthenticator(credential))
                count++;
        }

        return count;
    }

    /// <summary>
    /// Takes a pending enrollment once every check of its confirmation has passed and stores its authenticator, so one
    /// request alone stores it. The caller runs it on a bounded token of its own: a client that disconnects between the
    /// two would end the enrollment and hold no authenticator.
    /// </summary>
    /// <param name="storeManager">The unit of work that stores the authenticator.</param>
    /// <param name="store">The store that holds the credentials.</param>
    /// <param name="openIdContext">The context of the request.</param>
    /// <param name="owner">The owner of the enrollment.</param>
    /// <param name="enrollmentId">The handle of the enrollment.</param>
    /// <param name="credential">The authenticator.</param>
    /// <param name="secret">The secret of the authenticator.</param>
    /// <param name="cancellationToken">The token that bounds the work.</param>
    /// <returns><see langword="true"/> when the authenticator is stored, or <see langword="false"/> when the enrollment
    /// has ended.</returns>
    // See ADR-1351.
    private async ValueTask<bool> TryStoreAsync(
        IStoreManager storeManager,
        ILocalAccountCredentialStore store,
        OpenIdContext openIdContext,
        PendingEnrollmentOwner owner,
        string enrollmentId,
        PersistedLocalAccountCredential credential,
        ReadOnlyMemory<byte> secret,
        CancellationToken cancellationToken
    )
    {
        var isTaken = await PendingEnrollments.TakeAsync(
            openIdContext,
            owner,
            enrollmentId,
            cancellationToken
        );
        if (!isTaken)
            return false;

        await store.AddAsync(credential, secret, cancellationToken);
        await storeManager.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// Removes the authenticators past the limit after a confirmation stored one. A failure is logged, never thrown,
    /// and every authenticator is kept.
    /// </summary>
    /// <param name="context">The context of the request.</param>
    /// <param name="account">The account.</param>
    /// <param name="credentialId">The identifier of the authenticator the confirmation stored.</param>
    /// <param name="withdrawnOthers">The list that receives the removed authenticators of other confirmations.</param>
    /// <returns><see langword="true"/> when the account holds the stored authenticator.</returns>
    // See ADR-1567.
    [SuppressMessage(
        "Design",
        "NCID0003",
        Justification = "The work follows a committed change and runs on its own bounded token, so no caller can pass a token that drops it (ADR-1351)."
    )]
    private async ValueTask<bool> WithdrawExcessAsync(
        InteractiveSecondFactorEnrollmentContext context,
        PersistedLocalAccount account,
        string credentialId,
        List<PersistedLocalAccountCredential> withdrawnOthers
    )
    {
        // Confirmations at once each pass the check before the add, so each one checks again after its own save. The
        // authenticator is committed by then, so the caller's cancellation doesn't stop this.
        var isHeld = new StrongBox<bool>(true);
        try
        {
            await PostCommitWork.RunAsync(
                TimeProvider,
                static async (state, cancellationToken) =>
                    state.isHeld.Value = await state.Enroller.RemoveExcessAsync(
                        state.context,
                        state.credentialId,
                        state.withdrawnOthers,
                        cancellationToken
                    ),
                (Enroller: this, context, credentialId, withdrawnOthers, isHeld)
            );
        }
        catch (Exception exception)
        {
            // The authenticator is committed, so a failure here, its bound included, is logged and the confirmation
            // goes on to audit and mail it.
            var tenantId = account.TenantId;
            Logger.AuthenticatorLimitCheckFailed(exception, tenantId, account.LocalAccountId);
        }

        return isHeld.Value;
    }

    /// <summary>
    /// Removes the authenticators past the limit in one save. The store lists the credentials by their creation moment
    /// and then their identifier, so every confirmation at once agrees on which ones are past it.
    /// </summary>
    /// <param name="context">The context of the request.</param>
    /// <param name="credentialId">The identifier of the authenticator the confirmation stored.</param>
    /// <param name="withdrawnOthers">The list that receives the removed authenticators of other confirmations.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns><see langword="true"/> when the account holds the stored authenticator.</returns>
    private async ValueTask<bool> RemoveExcessAsync(
        InteractiveSecondFactorEnrollmentContext context,
        string credentialId,
        List<PersistedLocalAccountCredential> withdrawnOthers,
        CancellationToken cancellationToken
    )
    {
        var (isHeld, removed) = await LocalAccountCredentialSaves.RunAsync(
            static (state, _, token) =>
                state.Enroller.RemoveExcessOnceAsync(state.context, state.credentialId, token),
            (Enroller: this, context, credentialId),
            cancellationToken
        );
        foreach (var credential in removed)
        {
            if (!IsCredential(credential, credentialId))
                withdrawnOthers.Add(credential);
        }

        return isHeld;
    }

    /// <summary>
    /// Removes the authenticators past the limit in a unit of work of its own.
    /// </summary>
    /// <param name="context">The context of the request.</param>
    /// <param name="credentialId">The identifier of the authenticator the confirmation stored.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>Whether the account holds the stored authenticator, and the removed authenticators.</returns>
    private async ValueTask<(
        bool IsHeld,
        IReadOnlyList<PersistedLocalAccountCredential> Removed
    )> RemoveExcessOnceAsync(
        InteractiveSecondFactorEnrollmentContext context,
        string credentialId,
        CancellationToken cancellationToken
    )
    {
        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var found = await FindAccountAsync(storeManager, context, cancellationToken);
        if (found is not { Account: var account, Store: var store })
        {
            // The account was disabled or the kind turned off since the save, which removes no authenticator.
            return (true, []);
        }

        var credentials = await store.GetByAccountAsync(account.LocalAccountId, cancellationToken);
        var isHeld = false;
        var heldCount = 0;
        var excess = new List<PersistedLocalAccountCredential>();
        foreach (var credential in credentials)
        {
            if (!LocalAccountTotpSecondFactor.IsAuthenticator(credential))
                continue;

            if (heldCount == MaxAuthenticators)
            {
                excess.Add(credential);
                continue;
            }

            heldCount++;
            isHeld |= IsCredential(credential, credentialId);
        }

        if (excess.Count > 0)
        {
            foreach (var credential in excess)
                await store.RemoveAsync(credential, cancellationToken);

            await storeManager.SaveChangesAsync(cancellationToken);
        }

        return (isHeld, excess);
    }

    /// <summary>
    /// Determines whether a credential has an identifier.
    /// </summary>
    /// <param name="credential">The credential.</param>
    /// <param name="credentialId">The identifier.</param>
    /// <returns><see langword="true"/> when the credential has the identifier.</returns>
    private static bool IsCredential(
        PersistedLocalAccountCredential credential,
        string credentialId
    ) => string.Equals(credential.CredentialId, credentialId, StringComparison.Ordinal);

    /// <inheritdoc />
    public async ValueTask<bool> CanEnrollAsync(
        InteractiveSecondFactorEnrollmentContext context,
        CancellationToken cancellationToken
    )
    {
        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var found = await FindAccountAsync(storeManager, context, cancellationToken);
        return found is { Account: var account, Store: var store }
            && !await IsFullAsync(store, account, cancellationToken);
    }

    /// <inheritdoc />
    public async ValueTask<InteractiveSecondFactorEnrollmentResult> BeginAsync(
        InteractiveSecondFactorEnrollmentContext context,
        CancellationToken cancellationToken
    )
    {
        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var found = await FindAccountAsync(storeManager, context, cancellationToken);
        if (found is not { Account: var account, Store: var store })
        {
            return InteractiveSecondFactorEnrollmentResult.Refused(
                InteractiveSecondFactorErrors.Unavailable
            );
        }

        if (await IsFullAsync(store, account, cancellationToken))
        {
            return InteractiveSecondFactorEnrollmentResult.Refused(
                InteractiveSecondFactorErrors.TooManyCredentials
            );
        }

        using var secretOwner = BufferFactory.RentRandom(
            SecretLength,
            isSensitive: true,
            out Memory<byte> secret
        );
        var owner = CreateOwner(context, account);
        var enrollmentId = await PendingEnrollments.CreateAsync(
            context.OpenIdContext,
            owner,
            secret,
            cancellationToken
        );
        return InteractiveSecondFactorEnrollmentResult.Pending(enrollmentId);
    }

    /// <inheritdoc />
    public async ValueTask<InteractiveSecondFactorSetup?> GetSetupOrDefaultAsync(
        InteractiveSecondFactorEnrollmentContext context,
        string enrollmentId,
        CancellationToken cancellationToken
    )
    {
        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var found = await FindAccountAsync(storeManager, context, cancellationToken);
        if (found is not { Account: var account })
        {
            return null;
        }

        using var secretBuffer = BufferFactory.CreateContiguousBufferWriter(isSensitive: true);
        var owner = CreateOwner(context, account);
        var isRevealed = await PendingEnrollments.TryRevealAsync(
            context.OpenIdContext,
            owner,
            enrollmentId,
            secretBuffer,
            cancellationToken
        );
        if (!isRevealed)
        {
            return null;
        }

        // The app lists the code under the tenant's name and the name the end user signs in with.
        var tenant = context.OpenIdContext.Tenant;
        var displayName = tenant.SettingsProvider.Collection.GetValue(
            InteractiveSettingKeys.BrandingDisplayName
        );
        var issuer = string.IsNullOrEmpty(displayName)
            ? new Uri(tenant.Issuer, UriKind.Absolute).Host
            : displayName;
        var accountName = account.UserName ?? account.Email ?? account.LocalAccountId;
        return TotpSetups.Create(secretBuffer.WrittenSpan, issuer, accountName);
    }

    /// <inheritdoc />
    public async ValueTask<InteractiveSecondFactorEnrollmentResult> ConfirmAsync(
        InteractiveSecondFactorEnrollmentContext context,
        string enrollmentId,
        Secret<char> response,
        string name,
        CancellationToken cancellationToken
    )
    {
        // The name is judged first, so a name that is refused costs no attempt.
        if (NormalizeNameOrDefault(name) is not { } credentialName)
        {
            return InteractiveSecondFactorEnrollmentResult.Refused(
                InteractiveSecondFactorErrors.InvalidName
            );
        }

        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var found = await FindAccountAsync(storeManager, context, cancellationToken);
        if (found is not { Account: var account, Store: var store })
        {
            return InteractiveSecondFactorEnrollmentResult.Refused(
                InteractiveSecondFactorErrors.Unavailable
            );
        }

        // The identifier is read before the change, so nothing between the commit and its audit record can fail.
        var openIdContext = context.OpenIdContext;
        var subjectId = openIdContext.GetSubjectId(context.Principal);
        ArgumentException.ThrowIfNullOrEmpty(subjectId);

        // Each response is counted before it is judged, so concurrent guesses can't outrun the limit.
        var owner = CreateOwner(context, account);
        using var secretBuffer = BufferFactory.CreateContiguousBufferWriter(isSensitive: true);
        var remaining = await PendingEnrollments.CountAttemptAsync(
            openIdContext,
            owner,
            enrollmentId,
            cancellationToken
        );
        if (
            remaining is null
            || !await PendingEnrollments.TryRevealAsync(
                openIdContext,
                owner,
                enrollmentId,
                secretBuffer,
                cancellationToken
            )
        )
        {
            return InteractiveSecondFactorEnrollmentResult.Refused(
                InteractiveSecondFactorErrors.EnrollmentEnded
            );
        }

        var now = TimeProvider.GetUtcNow();
        if (FindStep(secretBuffer.WrittenSpan, response, now) is not { } step)
        {
            if (remaining > 0)
            {
                return InteractiveSecondFactorEnrollmentResult.Refused(
                    InteractiveSecondFactorErrors.InvalidCode
                );
            }

            await PendingEnrollments.TakeAsync(
                openIdContext,
                owner,
                enrollmentId,
                cancellationToken
            );
            return InteractiveSecondFactorEnrollmentResult.Refused(
                InteractiveSecondFactorErrors.EnrollmentEnded
            );
        }

        if (await IsFullAsync(store, account, cancellationToken))
        {
            return InteractiveSecondFactorEnrollmentResult.Refused(
                InteractiveSecondFactorErrors.TooManyCredentials
            );
        }

        // The step of the confirming code is stored as accepted, so that code can't sign in as well.
        var data = TotpCredentialData.CreateEnrolled(step);
        var credential = new PersistedLocalAccountCredential
        {
            TenantId = account.TenantId,
            LocalAccountId = account.LocalAccountId,
            CredentialId = CryptoService.GenerateResourceId(),
            Kind = Kind,
            Name = credentialName,
            CreatedWhen = now,
            Data = PayloadSerializer.Serialize(data, TotpJsonContext.Default.Options),
            ConcurrencyToken = string.Empty,
        };
        var isStored = new StrongBox<bool>();
        await PostCommitWork.RunAsync(
            TimeProvider,
            static async (state, cancellationToken) =>
                state.isStored.Value = await state.Enroller.TryStoreAsync(
                    state.storeManager,
                    state.store,
                    state.openIdContext,
                    state.owner,
                    state.enrollmentId,
                    state.credential,
                    state.secret,
                    cancellationToken
                ),
            (
                Enroller: this,
                storeManager,
                store,
                openIdContext,
                owner,
                enrollmentId,
                credential,
                secret: secretBuffer.WrittenMemory,
                isStored
            )
        );
        if (!isStored.Value)
        {
            return InteractiveSecondFactorEnrollmentResult.Refused(
                InteractiveSecondFactorErrors.EnrollmentEnded
            );
        }

        var kindName = GetDisplayName(context.Locale);
        var withdrawnOthers = new List<PersistedLocalAccountCredential>();
        var isHeld = await WithdrawExcessAsync(
            context,
            account,
            credential.CredentialId,
            withdrawnOthers
        );
        foreach (var withdrawn in withdrawnOthers)
        {
            await AuditEventRecorder.RecordSecondFactorRemovedAsync(
                openIdContext,
                subjectId,
                account.LocalAccountId,
                Kind,
                withdrawn.CredentialId
            );
            await Notifier.NotifyRemovedAsync(openIdContext, account, context.Locale, kindName);
        }

        if (!isHeld)
        {
            return InteractiveSecondFactorEnrollmentResult.Refused(
                InteractiveSecondFactorErrors.TooManyCredentials
            );
        }

        await AuditEventRecorder.RecordSecondFactorEnrolledAsync(
            openIdContext,
            subjectId,
            account.LocalAccountId,
            Kind,
            credential.CredentialId
        );
        await Notifier.NotifyAddedAsync(openIdContext, account, context.Locale, kindName);

        return InteractiveSecondFactorEnrollmentResult.Enrolled(credential.CredentialId);
    }

    /// <summary>
    /// Finds the time step of the code that confirms an enrollment.
    /// </summary>
    /// <param name="secret">The secret of the enrollment.</param>
    /// <param name="response">The code the end user presented.</param>
    /// <param name="now">The current time.</param>
    /// <returns>The time step, or <see langword="null"/> when the code is wrong.</returns>
    private static long? FindStep(
        ReadOnlySpan<byte> secret,
        Secret<char> response,
        DateTimeOffset now
    )
    {
        var responseChars = response.Reveal();
        if (!TotpCodes.TryParse(responseChars, TotpCredentialData.EnrolledDigits, out var code))
            return null;

        var data = TotpCredentialData.CreateEnrolled(lastAcceptedStep: 0);
        return TotpCodes.FindStep(data, secret, code, now);
    }
}
