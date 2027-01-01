// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using NCode.Buffers;
using NCode.Identity.OpenId.Accounts.Stores;
using NCode.Identity.OpenId.Authentication.Auditing;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Commands;
using NCode.Identity.OpenId.Authentication.Interactive;
using NCode.Identity.OpenId.Authentication.Passwords;
using NCode.Identity.OpenId.Authentication.Subject;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Errors;
using NCode.Identity.OpenId.PrincipalResolution;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Persistence.Stores;
using NCode.Mediator;

namespace NCode.Identity.OpenId.Accounts.Authentication;

/// <summary>
/// Provides the resource-owner password grant implementation of the
/// <see cref="ICommandResponseHandler{AuthenticatePasswordGrantCommand, AuthenticateSubjectDisposition}"/> seam, backed
/// by the configured <see cref="ILocalAccountStore"/>. This handler is registered only when the host opts into the
/// local-account authentication capability, so its mere presence is what enables the grant; the default
/// <c>NCode.Identity.OpenId.Authentication</c> handler reports the grant as unsupported when this capability is absent.
/// A store that rejects the credentials yields a failed (not unsupported) result, so the two cases stay distinct. A
/// password for an account that reached its limit of failed attempts is verified against the store's dummy hash and
/// refused, as a wrong one is. A connection that requires a second factor refuses the grant before any password is
/// verified, because the grant carries no second factor. An enabled account that holds a credential of a standalone
/// second-factor kind that is on, or of a kind no registered factor names, is refused after its password is verified,
/// for the same reason.
/// </summary>
internal class DefaultAuthenticatePasswordGrantHandler(
    IStoreManagerFactory storeManagerFactory,
    IConnectionResolver connectionResolver,
    LocalAccountStoreCatalog localAccountStoreCatalog,
    IPrincipalResolver principalResolver,
    IAuditEventRecorder auditEventRecorder,
    IPasswordAttemptLimiter passwordAttemptLimiter,
    IEnumerable<IInteractiveSecondFactor> secondFactors
) : ICommandResponseHandler<AuthenticatePasswordGrantCommand, AuthenticateSubjectDisposition>
{
    internal const string InvalidCredentialsErrorCode = "invalid_credentials";
    internal const string AttemptLimitReachedErrorCode = "attempt_limit_reached";

    internal const string SecondFactorRequiredErrorCode = "second_factor_required";

    internal const string InvalidCredentialsReason = "The provided credentials are invalid.";

    internal const string SecondFactorRequiredReason =
        "The connection requires a second factor, which the password grant cannot carry.";

    internal const string AuthenticatorHeldReason =
        "The account holds an authenticator, which the password grant cannot carry.";

    internal const string ConnectionNotUsableDescription =
        "The requested connection is not available for the password grant.";

    internal const string AttemptLimitReachedReason =
        "The account has reached its limit of failed password attempts.";

    private IStoreManagerFactory StoreManagerFactory { get; } = storeManagerFactory;
    private IConnectionResolver ConnectionResolver { get; } = connectionResolver;
    private LocalAccountStoreCatalog LocalAccountStoreCatalog { get; } = localAccountStoreCatalog;
    private IPrincipalResolver PrincipalResolver { get; } = principalResolver;
    private IAuditEventRecorder AuditEventRecorder { get; } = auditEventRecorder;
    private IPasswordAttemptLimiter PasswordAttemptLimiter { get; } = passwordAttemptLimiter;

    /// <summary>
    /// Gets the registered second factors by their kind.
    /// </summary>
    private IReadOnlyDictionary<string, IInteractiveSecondFactor> SecondFactorsByKind { get; } =
        IndexByKind(secondFactors);

    /// <summary>
    /// Indexes the registered second factors by their kind.
    /// </summary>
    /// <param name="secondFactors">The registered second factors.</param>
    /// <returns>The second factors by their kind.</returns>
    /// <exception cref="InvalidOperationException">A kind is blank or registered twice.</exception>
    private static Dictionary<string, IInteractiveSecondFactor> IndexByKind(
        IEnumerable<IInteractiveSecondFactor> secondFactors
    )
    {
        var index = new Dictionary<string, IInteractiveSecondFactor>(StringComparer.Ordinal);
        foreach (var factor in secondFactors)
        {
            if (string.IsNullOrWhiteSpace(factor.Kind))
            {
                var typeName = factor.GetType().FullName;
                throw new InvalidOperationException(
                    $"A second-factor kind of type '{typeName}' has no name."
                );
            }

            if (!index.TryAdd(factor.Kind, factor))
            {
                throw new InvalidOperationException(
                    $"The second-factor kind '{factor.Kind}' is registered twice."
                );
            }
        }

        return index;
    }

    internal virtual AuthenticateSubjectDisposition Failed() => new();

    internal virtual AuthenticateSubjectDisposition Authenticated(SubjectAuthentication ticket) =>
        new(ticket);

    /// <inheritdoc />
    public async ValueTask<AuthenticateSubjectDisposition> HandleAsync(
        AuthenticatePasswordGrantCommand command,
        CancellationToken cancellationToken
    )
    {
        var (openIdContext, client, tokenRequest, authenticationProperties) = command;

        // The grant serves only a local connection, which the request names or the client's default selects.
        var selection = await ConnectionResolver.SelectAsync(
            openIdContext,
            client.Settings,
            tokenRequest.Connection,
            cancellationToken
        );
        var connection = selection.Connection;
        if (
            selection.IsRefused
            || connection is null
            || !ConnectionStrategyNames.IsLocal(connection.Connection.Strategy)
        )
        {
            var description = selection.ErrorDescription ?? ConnectionNotUsableDescription;
            var error = openIdContext
                .ErrorFactory.InvalidRequest(description)
                .WithStatusCode(StatusCodes.Status400BadRequest);
            return new AuthenticateSubjectDisposition(error);
        }

        var username = tokenRequest.Username;
        var password = tokenRequest.Password;
        if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password))
        {
            return Failed();
        }

        // The password grant carries no second factor, so a connection that requires one refuses it before any password
        // is verified (ADR-1533).
        if (
            connection.Settings.GetValue(OpenIdSettingKeys.MfaRequired)
            || connection.Settings.GetValue(OpenIdSettingKeys.EmailMfaRequired)
        )
        {
            await AuditEventRecorder.RecordSubjectAuthenticationFailedAsync(
                openIdContext,
                SecondFactorRequiredErrorCode,
                SecondFactorRequiredReason,
                username,
                cancellationToken
            );
            return Failed();
        }

        var (result, holdsSecondFactor) = await VerifyCredentialsAsync(
            openIdContext,
            connection,
            username,
            password,
            cancellationToken
        );

        // A password refused at the limit is verified against the store's dummy hash and counts as a failure, as a
        // wrong one does, under the account key the store holds. See ADR-1237.
        if (result.IsVerified)
        {
            await PasswordAttemptLimiter.ResetAsync(
                openIdContext.Tenant.TenantId,
                connection.ConnectionId,
                result.AccountKey,
                cancellationToken
            );
        }
        else
        {
            // A failure is recorded even when the client disconnects.
            await PasswordAttemptLimiter.RecordFailureAsync(
                openIdContext,
                connection,
                result.AccountKey,
                CancellationToken.None
            );
        }

        if (result.IsRefused)
        {
            await AuditEventRecorder.RecordSubjectAuthenticationFailedAsync(
                openIdContext,
                AttemptLimitReachedErrorCode,
                AttemptLimitReachedReason,
                username,
                cancellationToken
            );
            return Failed();
        }

        var account = result.Account;
        if (account is not { IsEnabled: true })
        {
            await AuditEventRecorder.RecordSubjectAuthenticationFailedAsync(
                openIdContext,
                InvalidCredentialsErrorCode,
                InvalidCredentialsReason,
                username,
                cancellationToken
            );
            return Failed();
        }

        // An account that holds a standalone second factor, such as an authenticator, cannot sign in with a password
        // alone, so the grant refuses it (ADR-1566).
        if (holdsSecondFactor)
        {
            await AuditEventRecorder.RecordSubjectAuthenticationFailedAsync(
                openIdContext,
                SecondFactorRequiredErrorCode,
                AuthenticatorHeldReason,
                username,
                cancellationToken
            );
            return Failed();
        }

        var subjectCommand = new CreatePasswordGrantSubjectCommand(
            openIdContext,
            connection,
            account
        );
        var subject = await openIdContext.Mediator.SendAsync<
            CreatePasswordGrantSubjectCommand,
            ClaimsPrincipal
        >(subjectCommand, cancellationToken);

        // The account is an identity of its connection, so its identifier is never read as a principal's or a client's.
        // See ADR-1035.
        var identity = new ConnectionIdentity
        {
            Connection = connection,
            Subject = account.LocalAccountId,
            Issuer = null,
            User = subject,
        };
        var principalId = await PrincipalResolver.ResolvePrincipalIdAsync(
            openIdContext,
            identity,
            cancellationToken
        );

        var ticket = SubjectAuthentication.Create(
            openIdContext,
            OpenIdProtocol.GrantTypes.Password,
            authenticationProperties,
            subject,
            principalId
        );

        await AuditEventRecorder.RecordSubjectAuthenticatedAsync(
            openIdContext,
            principalId,
            cancellationToken
        );

        return Authenticated(ticket);
    }

    /// <summary>
    /// Determines whether the account holds a credential that is a second factor of its own, such as an authenticator.
    /// A credential of a kind that the connection's settings turn off doesn't count. A credential whose kind no
    /// registered factor names counts as held, so a host that registers no kind fails closed.
    /// </summary>
    /// <param name="storeManager">The store manager of the unit of work that verified the password.</param>
    /// <param name="connection">The connection that holds the account.</param>
    /// <param name="localAccountId">The identifier of the account.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>
    /// <see langword="true"/> when the account holds such a credential; otherwise, <see langword="false"/>.
    /// </returns>
    private async ValueTask<bool> HoldsStandaloneSecondFactorAsync(
        IStoreManager storeManager,
        ResolvedConnection connection,
        string localAccountId,
        CancellationToken cancellationToken
    )
    {
        var credentialStore = LocalAccountStoreCatalog.GetCredentialStoreOrDefault(
            storeManager,
            connection.Connection
        );
        if (credentialStore is null)
        {
            return false;
        }

        var credentials = await credentialStore.GetByAccountAsync(
            localAccountId,
            cancellationToken
        );
        foreach (var credential in credentials)
        {
            // A credential the host can't judge counts as an authenticator, so a host without the interactive surface,
            // which registers no kind, fails closed.
            if (
                !SecondFactorsByKind.TryGetValue(credential.Kind, out var factor)
                || (factor.IsStandalone && factor.IsEnabled(connection))
            )
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Verifies a password against the account's stored credential in one unit of work, and reads whether a verified,
    /// enabled account holds a standalone second factor.
    /// </summary>
    /// <param name="openIdContext">The context of the current request.</param>
    /// <param name="connection">The connection that holds the account.</param>
    /// <param name="userName">The user name the client supplied.</param>
    /// <param name="password">The password the client supplied.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>
    /// A tuple whose <c>Result</c> is the outcome of the verification and whose <c>HoldsStandaloneSecondFactor</c> is
    /// <see langword="true"/> when the password is verified, the account is enabled and it holds a credential that is a
    /// second factor of its own.
    /// </returns>
    private async ValueTask<(
        LocalAccountVerificationResult Result,
        bool HoldsStandaloneSecondFactor
    )> VerifyCredentialsAsync(
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        string userName,
        string password,
        CancellationToken cancellationToken
    )
    {
        // Encode the password into a pinned, zeroed-on-return buffer so the credential never lingers on the GC heap.
        using var owner = SecureEncoding.UTF8.RentBytes(
            password,
            isSensitive: true,
            out Memory<byte> buffer
        );

        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var store = LocalAccountStoreCatalog.GetStore(storeManager, connection.Connection);
        var mode = connection.Settings.GetValue(OpenIdSettingKeys.LocalAccountIdentifier);
        var identifier = LocalAccountSignInIdentifier.ForSubmitted(
            connection.ConnectionId,
            mode,
            userName
        );

        // The store asks the gate once, with the account key it holds, between its lookup and its verification. The
        // gate refuses a result that a store verified after a refusal and fails a store that never asked, so no store
        // lifts the limit. See ADR-1237.
        var gate = new PasswordAttemptGate(PasswordAttemptLimiter, openIdContext, connection);
        var storedResult = await store.VerifyCredentialAsync(
            identifier,
            buffer,
            gate.IsRefusedAsync,
            cancellationToken
        );
        var result = gate.Enforce(storedResult);

        // An enabled account that holds a standalone second factor is read in this unit of work too.
        var holdsSecondFactor = false;
        if (result is { IsVerified: true, Account: { IsEnabled: true } account })
        {
            holdsSecondFactor = await HoldsStandaloneSecondFactorAsync(
                storeManager,
                connection,
                account.LocalAccountId,
                cancellationToken
            );
        }

        // Persist a transparent rehash-on-verify, when one occurred, within this unit of work.
        if (result.IsVerified)
        {
            await storeManager.SaveChangesAsync(cancellationToken);
        }

        return (result, holdsSecondFactor);
    }
}
