// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using Microsoft.Extensions.Logging;
using NCode.Identity.OpenId.Authentication.Interactive.Logging;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.Persistence;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// Records in a session's proof what a committed change proved of its end user: a completed sign-in, a confirmed
/// password or a completed second factor. The session is stored, the password's failed attempts are cleared, or the
/// factor is stored or its code is spent, by then, so each write runs on its own bounded token, and a failure is
/// logged, never thrown: without the record, the next change of second factors asks the end user to confirm themselves.
/// </summary>
// See ADR-1351 and ADR-1566.
[SuppressMessage(
    "Design",
    "NCID0003",
    Justification = "The work follows a committed change and runs on its own bounded token, so no caller can pass a token that drops it (ADR-1351)."
)]
internal sealed class InteractiveSessionProofRecorder(
    IInteractiveSessionProofs sessionProofs,
    TimeProvider timeProvider,
    ILogger<InteractiveSessionProofRecorder> logger
)
{
    /// <summary>
    /// Gets the recent proofs of the sessions' end users.
    /// </summary>
    private IInteractiveSessionProofs SessionProofs { get; } = sessionProofs;

    /// <summary>
    /// Gets the clock that bounds each write.
    /// </summary>
    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <summary>
    /// Gets the logger of the writes that fail.
    /// </summary>
    private ILogger<InteractiveSessionProofRecorder> Logger { get; } = logger;

    /// <summary>
    /// Starts the proof of a session that a sign-in created, or whose end user confirmed their password.
    /// </summary>
    /// <param name="openIdContext">The context of the request, whose tenant holds the session.</param>
    /// <param name="principal">The principal of the end user.</param>
    /// <param name="sessionId">The identifier of the session.</param>
    /// <param name="hasFactor">Whether a second factor that raises the authentication context completed the
    /// sign-in.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    public async ValueTask RecordStartAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal principal,
        string sessionId,
        bool hasFactor
    ) =>
        await RecordAsync(
            openIdContext,
            principal,
            static (state, cancellationToken) =>
                state.SessionProofs.StartAsync(
                    state.openIdContext,
                    state.sessionId,
                    state.hasFactor,
                    cancellationToken
                ),
            (SessionProofs, openIdContext, sessionId, hasFactor)
        );

    /// <summary>
    /// Records a completed second factor in the proof of a session, whose pending factor it ends.
    /// </summary>
    /// <param name="openIdContext">The context of the request, whose tenant holds the session.</param>
    /// <param name="principal">The principal of the end user.</param>
    /// <param name="sessionId">The identifier of the session.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    public async ValueTask RecordFactorAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal principal,
        string sessionId
    ) =>
        await RecordAsync(
            openIdContext,
            principal,
            static (state, cancellationToken) =>
                state.SessionProofs.UpdateAsync(
                    state.openIdContext,
                    state.sessionId,
                    proof =>
                        proof with
                        {
                            HasFactor = true,
                            PendingKind = null,
                            PendingFlowId = null,
                        },
                    cancellationToken
                ),
            (SessionProofs, openIdContext, sessionId)
        );

    /// <summary>
    /// Runs a write of a proof on its own bounded token and logs its failure.
    /// </summary>
    /// <param name="openIdContext">The context of the request, whose tenant holds the session.</param>
    /// <param name="principal">The principal of the end user, which a failure is logged for.</param>
    /// <param name="write">The write.</param>
    /// <param name="state">The state to pass to <paramref name="write"/>.</param>
    /// <typeparam name="TState">The type of the state.</typeparam>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    private async ValueTask RecordAsync<TState>(
        OpenIdContext openIdContext,
        ClaimsPrincipal principal,
        Func<TState, CancellationToken, ValueTask> write,
        TState state
    )
    {
        try
        {
            await PostCommitWork.RunAsync(TimeProvider, write, state);
        }
        catch (Exception exception)
        {
            var tenantId = openIdContext.Tenant.TenantId;
            var subjectId = openIdContext.GetSubjectId(principal) ?? string.Empty;
            Logger.SessionProofNotRecorded(exception, tenantId, subjectId);
        }
    }
}
