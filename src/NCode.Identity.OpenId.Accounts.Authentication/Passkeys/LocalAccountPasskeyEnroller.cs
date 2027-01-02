// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Buffers;
using NCode.Identity.Cryptography;
using NCode.Identity.Json;
using NCode.Identity.OpenId.Accounts.Authentication.Enrollments;
using NCode.Identity.OpenId.Accounts.Authentication.SecondFactorNotices;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Accounts.Stores;
using NCode.Identity.OpenId.Authentication.Auditing;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.WebAuthn;

namespace NCode.Identity.OpenId.Accounts.Authentication.Passkeys;

/// <summary>
/// Provides the local-account implementation of the <see cref="IInteractiveSecondFactorEnroller"/> seam for the
/// <see cref="SecondFactorKinds.Passkey"/> kind, backed by the configured <see cref="ILocalAccountCredentialStore"/>.
/// The challenge of the registration waits in a pending enrollment, and the account holds the passkey once the
/// authenticator's response to that challenge is verified. It audits each stored passkey and mails the account's
/// address about it.
/// </summary>
// See ADR-1566 and ADR-1568.
internal sealed class LocalAccountPasskeyEnroller(
    IStoreManagerFactory storeManagerFactory,
    LocalAccountSignedInAccountFinder signedInAccountFinder,
    IPendingEnrollments pendingEnrollments,
    IWebAuthnCeremonies webAuthnCeremonies,
    ICryptoService cryptoService,
    IPersistedPayloadSerializer payloadSerializer,
    LocalAccountSecondFactorNotifier notifier,
    IAuditEventRecorder auditEventRecorder,
    TimeProvider timeProvider
) : IInteractiveSecondFactorEnroller
{
    /// <summary>
    /// The number of passkeys an account holds at most.
    /// </summary>
    internal const int MaxPasskeys = 10;

    /// <summary>
    /// The number of random bytes of a registration's challenge.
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
    /// Gets the enrollments that wait for their confirmation.
    /// </summary>
    private IPendingEnrollments PendingEnrollments { get; } = pendingEnrollments;

    /// <summary>
    /// Gets the ceremonies that create the options of a registration and verify its response.
    /// </summary>
    private IWebAuthnCeremonies WebAuthnCeremonies { get; } = webAuthnCeremonies;

    /// <summary>
    /// Gets the service that generates the identifier of a stored passkey.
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
    /// Gets the clock that dates a stored passkey.
    /// </summary>
    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <inheritdoc />
    public string Kind => SecondFactorKinds.Passkey;

    /// <inheritdoc />
    public bool RequiresScript => true;

    /// <inheritdoc />
    public int MaxNameLength => AccountMaxLengths.CredentialName;

    /// <inheritdoc />
    public string GetDisplayName(InteractiveLocale locale) => locale.Messages.PasskeyName;

    /// <summary>
    /// Normalizes the name the end user gives a passkey.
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
        if (!context.Connection.Settings.GetValue(OpenIdSettingKeys.PasskeyEnabled))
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
    /// Creates the registration options of an account, which exclude the passkeys it holds.
    /// </summary>
    /// <param name="relyingParty">The relying party of the tenant.</param>
    /// <param name="account">The account that enrolls.</param>
    /// <param name="held">The passkeys the account holds.</param>
    /// <param name="challenge">The challenge of the registration.</param>
    /// <returns>The options as JSON.</returns>
    private string CreateOptions(
        WebAuthnRelyingParty relyingParty,
        PersistedLocalAccount account,
        IReadOnlyList<PersistedLocalAccountCredential> held,
        ReadOnlyMemory<byte> challenge
    )
    {
        var name = account.UserName ?? account.Email ?? account.LocalAccountId;
        var userId = PasskeyRelyingParties.CreateUserId(
            account.TenantId,
            account.ConnectionId,
            account.LocalAccountId
        );
        var excluded = new List<WebAuthnCredentialDescriptor>(held.Count);
        foreach (var credential in held)
        {
            var data = PayloadSerializer.Deserialize<PasskeyCredentialData>(
                credential.Data,
                PasskeyJsonContext.Default.Options
            );
            var id = BinaryTextEncoding.DecodeToArray(
                data.CredentialId,
                BinaryTextFormat.Base64UrlStrict
            );
            var descriptor = new WebAuthnCredentialDescriptor
            {
                Id = id,
                Transports = data.Transports,
            };
            excluded.Add(descriptor);
        }

        var request = new WebAuthnRegistrationOptionsRequest
        {
            RelyingParty = relyingParty,
            User = new WebAuthnUser
            {
                Id = userId,
                Name = name,
                DisplayName = account.DisplayName ?? name,
            },
            Challenge = challenge,
            ExcludeCredentials = excluded,
        };
        return WebAuthnCeremonies.CreateRegistrationOptions(request);
    }

    /// <inheritdoc />
    public async ValueTask<bool> CanEnrollAsync(
        InteractiveSecondFactorEnrollmentContext context,
        CancellationToken cancellationToken
    )
    {
        if (!PasskeyRelyingParties.TryCreate(context.OpenIdContext, out _))
        {
            return false;
        }

        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var found = await FindAccountAsync(storeManager, context, cancellationToken);
        if (found is not { Account: var account, Store: var store })
        {
            return false;
        }

        var credentials = await store.GetByAccountAsync(account.LocalAccountId, cancellationToken);
        return credentials.OfKind(Kind).Count < MaxPasskeys;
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

        var credentials = await store.GetByAccountAsync(account.LocalAccountId, cancellationToken);
        if (credentials.OfKind(Kind).Count >= MaxPasskeys)
        {
            return InteractiveSecondFactorEnrollmentResult.Refused(
                InteractiveSecondFactorErrors.TooManyCredentials
            );
        }

        using var challengeOwner = BufferFactory.RentRandom(
            ChallengeLength,
            isSensitive: false,
            out Memory<byte> challenge
        );
        var owner = CreateOwner(context, account);
        var enrollmentId = await PendingEnrollments.CreateAsync(
            context.OpenIdContext,
            owner,
            challenge,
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
        if (!PasskeyRelyingParties.TryCreate(context.OpenIdContext, out var relyingParty))
        {
            return null;
        }

        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var found = await FindAccountAsync(storeManager, context, cancellationToken);
        if (found is not { Account: var account, Store: var store })
        {
            return null;
        }

        using var challengeBuffer = BufferFactory.CreateContiguousBufferWriter(isSensitive: false);
        var owner = CreateOwner(context, account);
        var isRevealed = await PendingEnrollments.TryRevealAsync(
            context.OpenIdContext,
            owner,
            enrollmentId,
            challengeBuffer,
            cancellationToken
        );
        if (!isRevealed)
        {
            return null;
        }

        var credentials = await store.GetByAccountAsync(account.LocalAccountId, cancellationToken);
        var held = credentials.OfKind(Kind);
        var options = CreateOptions(relyingParty, account, held, challengeBuffer.WrittenMemory);
        return new InteractiveSecondFactorSetup(options);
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
        // The name is judged first, so a name that is refused takes nothing.
        if (NormalizeNameOrDefault(name) is not { } credentialName)
        {
            return InteractiveSecondFactorEnrollmentResult.Refused(
                InteractiveSecondFactorErrors.InvalidName
            );
        }

        if (!PasskeyRelyingParties.TryCreate(context.OpenIdContext, out var relyingParty))
        {
            return InteractiveSecondFactorEnrollmentResult.Refused(
                InteractiveSecondFactorErrors.Unavailable
            );
        }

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

        using var challengeBuffer = BufferFactory.CreateContiguousBufferWriter(isSensitive: false);
        var owner = CreateOwner(context, account);
        var isRevealed = await PendingEnrollments.TryRevealAsync(
            openIdContext,
            owner,
            enrollmentId,
            challengeBuffer,
            cancellationToken
        );
        if (!isRevealed)
        {
            return InteractiveSecondFactorEnrollmentResult.Refused(
                InteractiveSecondFactorErrors.EnrollmentEnded
            );
        }

        // Any response, right or wrong, spends the challenge before it is judged (ADR-1568 decision 8), so a challenge
        // answers once.
        var isTaken = await PendingEnrollments.TakeAsync(
            openIdContext,
            owner,
            enrollmentId,
            cancellationToken
        );
        if (!isTaken)
        {
            return InteractiveSecondFactorEnrollmentResult.Refused(
                InteractiveSecondFactorErrors.EnrollmentEnded
            );
        }

        // A WebAuthn response is public key material, not a secret (ADR-1568 decision 13), so its text is read as a
        // string for the JSON reader.
        var responseText = response.Reveal().ToString();
        var verificationRequest = new WebAuthnRegistrationVerificationRequest
        {
            RelyingParty = relyingParty,
            Challenge = challengeBuffer.WrittenMemory,
            Response = responseText,
        };
        var verification = WebAuthnCeremonies.VerifyRegistration(verificationRequest);
        if (!verification.IsVerified)
        {
            return InteractiveSecondFactorEnrollmentResult.Refused(
                InteractiveSecondFactorErrors.InvalidPasskey
            );
        }

        var (error, credentialId) = await LocalAccountCredentialSaves.RunAsync(
            static (state, _, token) =>
                state.Enroller.StoreOnceAsync(
                    state.context,
                    state.credentialName,
                    state.relyingParty,
                    state.registered,
                    token
                ),
            (
                Enroller: this,
                context,
                credentialName,
                relyingParty,
                registered: verification.Credential
            ),
            cancellationToken
        );
        if (error is not null)
        {
            return InteractiveSecondFactorEnrollmentResult.Refused(error);
        }

        ArgumentException.ThrowIfNullOrEmpty(credentialId);
        var kindName = GetDisplayName(context.Locale);
        await AuditEventRecorder.RecordSecondFactorEnrolledAsync(
            openIdContext,
            subjectId,
            account.LocalAccountId,
            Kind,
            credentialId
        );
        await Notifier.NotifyAddedAsync(openIdContext, account, context.Locale, kindName);

        return InteractiveSecondFactorEnrollmentResult.Enrolled(credentialId);
    }

    /// <summary>
    /// Stores a verified passkey in a unit of work of its own, once the account holds fewer than the most it can and no
    /// credential of the kind has the passkey's identifier.
    /// </summary>
    /// <param name="context">The context of the request.</param>
    /// <param name="credentialName">The name of the passkey.</param>
    /// <param name="relyingParty">The relying party of the tenant.</param>
    /// <param name="registered">The verified credential.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The error that refuses the passkey, or the identifier of the stored credential.</returns>
    private async ValueTask<(string? Error, string? CredentialId)> StoreOnceAsync(
        InteractiveSecondFactorEnrollmentContext context,
        string credentialName,
        WebAuthnRelyingParty relyingParty,
        WebAuthnRegisteredCredential registered,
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
        if (credentials.OfKind(Kind).Count >= MaxPasskeys)
        {
            return (InteractiveSecondFactorErrors.TooManyCredentials, null);
        }

        var externalId = PasskeyRelyingParties.CreateExternalId(registered.Id.Span);
        var existing = await store.GetByExternalIdOrDefaultAsync(
            Kind,
            externalId,
            cancellationToken
        );
        if (existing is not null)
        {
            return (InteractiveSecondFactorErrors.InvalidPasskey, null);
        }

        var data = new PasskeyCredentialData
        {
            CredentialId = BinaryTextEncoding.EncodeToString(
                registered.Id.Span,
                BinaryTextFormat.Base64UrlStrict
            ),
            PublicKey = BinaryTextEncoding.EncodeToString(
                registered.PublicKey.Span,
                BinaryTextFormat.Base64UrlStrict
            ),
            RelyingPartyId = relyingParty.Id,
            SignCount = registered.SignCount,
            Transports = registered.Transports,
            IsUserVerified = registered.IsUserVerified,
            IsBackupEligible = registered.IsBackupEligible,
            IsBackedUp = registered.IsBackedUp,
            Aaguid = registered.Aaguid,
        };
        var credential = new PersistedLocalAccountCredential
        {
            TenantId = account.TenantId,
            LocalAccountId = account.LocalAccountId,
            CredentialId = CryptoService.GenerateResourceId(),
            Kind = Kind,
            Name = credentialName,
            ExternalId = externalId,
            CreatedWhen = TimeProvider.GetUtcNow(),
            Data = PayloadSerializer.Serialize(data, PasskeyJsonContext.Default.Options),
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
            return (InteractiveSecondFactorErrors.InvalidPasskey, null);
        }

        await storeManager.SaveChangesAsync(cancellationToken);
        return (null, credential.CredentialId);
    }
}
