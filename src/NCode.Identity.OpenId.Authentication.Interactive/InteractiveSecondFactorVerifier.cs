// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using NCode.Buffers;
using NCode.Identity.OpenId.Authentication.Passwords;
using NCode.Identity.OpenId.Authentication.Subject;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// Reads which second factors an account holds and judges a response to one under the limit on failed attempts, for the
/// sign-in and for the confirmation before a change of second factors alike.
/// </summary>
// See ADR-1566.
internal sealed class InteractiveSecondFactorVerifier(
    IInteractiveSecondFactorCatalog catalog,
    IPasswordAttemptLimiter passwordAttemptLimiter,
    IPostCommitSecurityEffects postCommitSecurityEffects
)
{
    /// <summary>
    /// The prefix of the account key under which the attempts of the kinds that raise the authentication context count.
    /// </summary>
    private const string AttemptKeyPrefix = "second-factor:";

    /// <summary>
    /// Gets the catalog of the registered kinds of second factor.
    /// </summary>
    private IInteractiveSecondFactorCatalog Catalog { get; } = catalog;

    /// <summary>
    /// Gets the limiter that counts the failed attempts of an account.
    /// </summary>
    private IPasswordAttemptLimiter PasswordAttemptLimiter { get; } = passwordAttemptLimiter;

    /// <summary>
    /// Gets the security effects that follow a committed change.
    /// </summary>
    private IPostCommitSecurityEffects PostCommitSecurityEffects { get; } =
        postCommitSecurityEffects;

    /// <summary>
    /// Reads whether an account holds an authenticator and which of its second factors the end user can complete. Each
    /// kind's state is read once.
    /// </summary>
    /// <param name="openIdContext">The context of the request.</param>
    /// <param name="connection">The connection the end user signed in through.</param>
    /// <param name="principal">The principal of the end user.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The second factors the account holds.</returns>
    public async ValueTask<InteractiveHeldFactors> GetHeldAsync(
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken
    )
    {
        var states = new Dictionary<IInteractiveSecondFactor, InteractiveSecondFactorState>();
        var holdsAuthenticator = false;
        foreach (var factor in Catalog.Factors)
        {
            if (!factor.IsStandalone)
                continue;

            var state = await factor.GetStateAsync(
                openIdContext,
                connection,
                principal,
                cancellationToken
            );
            states[factor] = state;
            holdsAuthenticator |= state.HoldsCredential;
        }

        if (!holdsAuthenticator)
            return new InteractiveHeldFactors(false, []);

        var completable = new List<IInteractiveSecondFactor>();
        foreach (var factor in Catalog.Factors)
        {
            if (!factor.RaisesAuthenticationContext)
                continue;

            if (!states.TryGetValue(factor, out var state))
            {
                state = await factor.GetStateAsync(
                    openIdContext,
                    connection,
                    principal,
                    cancellationToken
                );
            }

            if (state.CanComplete)
                completable.Add(factor);
        }

        return new InteractiveHeldFactors(true, completable);
    }

    /// <summary>
    /// Judges the end user's response to a second factor. A kind that raises the authentication context counts each
    /// attempt before it is judged, in a counter per account, so concurrent guesses can't outrun the limit and a
    /// guessed response is limited as a guessed password is; a completed factor clears the count.
    /// </summary>
    /// <param name="openIdContext">The context of the request.</param>
    /// <param name="connection">The connection the end user signed in through.</param>
    /// <param name="principal">The principal of the end user.</param>
    /// <param name="subjectId">The identifier of the subject whose attempts are counted.</param>
    /// <param name="factor">The second factor.</param>
    /// <param name="flowId">The handle the factor's challenge began with.</param>
    /// <param name="response">The response of the end user.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The factor's result, or a refusal with <see cref="InteractiveSecondFactorErrors.TooManyAttempts"/> when
    /// the account reached the limit.</returns>
    public async ValueTask<InteractiveSecondFactorCompleteResult> CompleteAsync(
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        ClaimsPrincipal principal,
        string subjectId,
        IInteractiveSecondFactor factor,
        string flowId,
        Secret<char> response,
        CancellationToken cancellationToken
    )
    {
        var attemptKey = AttemptKeyPrefix + subjectId;
        if (factor.RaisesAuthenticationContext)
        {
            var isLimitReached = await PasswordAttemptLimiter.IsLimitReachedAsync(
                openIdContext,
                connection,
                attemptKey,
                cancellationToken
            );
            if (isLimitReached)
            {
                return InteractiveSecondFactorCompleteResult.Refused(
                    InteractiveSecondFactorErrors.TooManyAttempts
                );
            }

            // An attempt is counted even when the client disconnects, so leaving early hides no guess. See ADR-1237.
            await PasswordAttemptLimiter.RecordFailureAsync(
                openIdContext,
                connection,
                attemptKey,
                CancellationToken.None
            );
        }

        var result = await factor.CompleteAsync(
            openIdContext,
            connection,
            principal,
            flowId,
            response,
            cancellationToken
        );
        if (result.IsAccepted && factor.RaisesAuthenticationContext)
        {
            // The factor is spent, so clearing its count follows a committed change: it runs on its own bounded token
            // and a failure is logged. See ADR-1351.
            await PostCommitSecurityEffects.ResetPasswordAttemptsAsync(
                openIdContext.Tenant.TenantId,
                connection.ConnectionId,
                attemptKey
            );
        }

        return result;
    }
}
