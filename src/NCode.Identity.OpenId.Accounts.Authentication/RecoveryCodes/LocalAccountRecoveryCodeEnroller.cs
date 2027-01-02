// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Buffers;
using NCode.Identity.Cryptography;
using NCode.Identity.Json;
using NCode.Identity.OpenId.Accounts.Authentication.SecondFactorNotices;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Accounts.Stores;
using NCode.Identity.OpenId.Authentication.Auditing;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.OpenId.Accounts.Authentication.RecoveryCodes;

/// <summary>
/// Provides the local-account implementation of the <see cref="IInteractiveSecondFactorEnroller"/> seam for the
/// <see cref="SecondFactorKinds.RecoveryCode"/> kind, backed by the configured
/// <see cref="ILocalAccountCredentialStore"/>. It generates a set of codes in one request, stores only their hashes in
/// place of the set the account holds, and hands the codes to the end user once. It audits each stored set.
/// </summary>
// See ADR-1567.
internal sealed class LocalAccountRecoveryCodeEnroller(
    IStoreManagerFactory storeManagerFactory,
    LocalAccountSignedInAccountFinder signedInAccountFinder,
    ICryptoService cryptoService,
    IPersistedPayloadSerializer payloadSerializer,
    IAuditEventRecorder auditEventRecorder,
    LocalAccountSecondFactorNotifier notifier,
    TimeProvider timeProvider
) : IInteractiveSecondFactorEnroller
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
    /// Gets the service that generates the identifier of a stored set.
    /// </summary>
    private ICryptoService CryptoService { get; } = cryptoService;

    /// <summary>
    /// Gets the serializer of the data of a credential.
    /// </summary>
    private IPersistedPayloadSerializer PayloadSerializer { get; } = payloadSerializer;

    /// <summary>
    /// Gets the recorder of the audit events.
    /// </summary>
    private IAuditEventRecorder AuditEventRecorder { get; } = auditEventRecorder;

    /// <summary>
    /// Gets the notifier that mails the account about a new set.
    /// </summary>
    private LocalAccountSecondFactorNotifier Notifier { get; } = notifier;

    /// <summary>
    /// Gets the clock that dates a stored set.
    /// </summary>
    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <inheritdoc />
    public string Kind => SecondFactorKinds.RecoveryCode;

    /// <inheritdoc />
    public bool RequiresScript => false;

    /// <inheritdoc />
    public int MaxNameLength => AccountMaxLengths.CredentialName;

    /// <inheritdoc />
    public string GetDisplayName(InteractiveLocale locale) => locale.Messages.RecoveryCodesName;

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
        if (!context.Connection.Settings.GetValue(OpenIdSettingKeys.RecoveryCodesEnabled))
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

    /// <inheritdoc />
    public async ValueTask<bool> CanEnrollAsync(
        InteractiveSecondFactorEnrollmentContext context,
        CancellationToken cancellationToken
    )
    {
        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var found = await FindAccountAsync(storeManager, context, cancellationToken);
        if (found is not { Account: var account, Store: var store })
        {
            return false;
        }

        var credentials = await store.GetByAccountAsync(account.LocalAccountId, cancellationToken);
        return HoldsOtherKind(credentials);
    }

    /// <summary>
    /// Determines whether the credentials include one of another kind. A set of codes is a fallback for another second
    /// factor and never replaces one, so an account without one can't hold a set.
    /// </summary>
    /// <param name="credentials">The credentials of the account.</param>
    /// <returns><see langword="true"/> when one of them isn't a set of recovery codes; otherwise,
    /// <see langword="false"/>.</returns>
    private bool HoldsOtherKind(IReadOnlyList<PersistedLocalAccountCredential> credentials)
    {
        foreach (var credential in credentials)
        {
            if (!string.Equals(credential.Kind, Kind, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <inheritdoc />
    public async ValueTask<InteractiveSecondFactorEnrollmentResult> BeginAsync(
        InteractiveSecondFactorEnrollmentContext context,
        CancellationToken cancellationToken
    )
    {
        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var found = await FindAccountAsync(storeManager, context, cancellationToken);
        if (found is not { Account: var account })
        {
            return InteractiveSecondFactorEnrollmentResult.Refused(
                InteractiveSecondFactorErrors.Unavailable
            );
        }

        // The identifier is read before the change, so nothing between the commit and its audit record can fail.
        var openIdContext = context.OpenIdContext;
        var subjectId = openIdContext.GetSubjectId(context.Principal);
        ArgumentException.ThrowIfNullOrEmpty(subjectId);

        var hashes = new string[RecoveryCodeSets.CodeCount];
        var issued = RecoveryCodeSets.Generate(hashes);

        var data = new RecoveryCodeData(hashes);
        var name = GetDisplayName(context.Locale);
        try
        {
            var (error, credentialId) = await LocalAccountCredentialSaves.RunAsync(
                static (state, _, token) =>
                    state.Enroller.StoreOnceAsync(state.context, state.name, state.data, token),
                (Enroller: this, context, name, data),
                cancellationToken
            );
            if (error is not null)
            {
                issued.Dispose();
                return InteractiveSecondFactorEnrollmentResult.Refused(error);
            }

            ArgumentException.ThrowIfNullOrEmpty(credentialId);
            await AuditEventRecorder.RecordSecondFactorEnrolledAsync(
                openIdContext,
                subjectId,
                account.LocalAccountId,
                Kind,
                credentialId
            );
            await Notifier.NotifyRecoveryCodesIssuedAsync(openIdContext, account, context.Locale);

            return InteractiveSecondFactorEnrollmentResult.Issued(credentialId, issued);
        }
        catch
        {
            issued.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Replaces the set the account holds with a new one in a unit of work of its own.
    /// </summary>
    /// <param name="context">The context of the request.</param>
    /// <param name="name">The name of the set.</param>
    /// <param name="data">The data of the set.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The error that refuses the set, or the identifier of the stored credential.</returns>
    private async ValueTask<(string? Error, string? CredentialId)> StoreOnceAsync(
        InteractiveSecondFactorEnrollmentContext context,
        string name,
        RecoveryCodeData data,
        CancellationToken cancellationToken
    )
    {
        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var found = await FindAccountAsync(storeManager, context, cancellationToken);
        if (found is not { Account: var account, Store: var store })
        {
            return (InteractiveSecondFactorErrors.Unavailable, null);
        }

        var credentials = await store.GetByAccountAsync(account.LocalAccountId, cancellationToken);
        if (!HoldsOtherKind(credentials))
        {
            return (InteractiveSecondFactorErrors.Unavailable, null);
        }

        foreach (var held in credentials.OfKind(Kind))
        {
            await store.RemoveAsync(held, cancellationToken);
        }

        var credential = new PersistedLocalAccountCredential
        {
            TenantId = account.TenantId,
            LocalAccountId = account.LocalAccountId,
            CredentialId = CryptoService.GenerateResourceId(),
            Kind = Kind,
            Name = name,
            CreatedWhen = TimeProvider.GetUtcNow(),
            Data = PayloadSerializer.Serialize(data, RecoveryCodeJsonContext.Default.Options),
            HasSecret = false,
            ConcurrencyToken = string.Empty,
        };
        var isAdded = await store.AddAsync(
            credential,
            ReadOnlyMemory<byte>.Empty,
            cancellationToken
        );
        if (!isAdded)
        {
            return (InteractiveSecondFactorErrors.Unavailable, null);
        }

        await storeManager.SaveChangesAsync(cancellationToken);
        return (null, credential.CredentialId);
    }

    /// <inheritdoc />
    public ValueTask<InteractiveSecondFactorSetup?> GetSetupOrDefaultAsync(
        InteractiveSecondFactorEnrollmentContext context,
        string enrollmentId,
        CancellationToken cancellationToken
    ) => ValueTask.FromResult<InteractiveSecondFactorSetup?>(null);

    /// <inheritdoc />
    public ValueTask<InteractiveSecondFactorEnrollmentResult> ConfirmAsync(
        InteractiveSecondFactorEnrollmentContext context,
        string enrollmentId,
        Secret<char> response,
        string name,
        CancellationToken cancellationToken
    )
    {
        var refused = InteractiveSecondFactorEnrollmentResult.Refused(
            InteractiveSecondFactorErrors.EnrollmentEnded
        );
        return ValueTask.FromResult(refused);
    }
}
