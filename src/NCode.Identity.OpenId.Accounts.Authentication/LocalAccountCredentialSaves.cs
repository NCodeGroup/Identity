// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.OpenId.Accounts.Authentication;

/// <summary>
/// Saves a changed second-factor credential while other requests change the account's credentials at the same time:
/// each attempt reads the credentials again, and a save that loses to another request is tried again.
/// </summary>
// See ADR-1222 and ADR-1566.
internal static class LocalAccountCredentialSaves
{
    /// <summary>
    /// The number of attempts in total, each of which reads the credentials again.
    /// </summary>
    public const int MaxAttempts = 3;

    /// <summary>
    /// Runs an attempt to read, change and save credentials until its save loses to no other request. The attempt only
    /// reads, changes and saves, in a unit of work of its own: what follows the save belongs after this call, so it
    /// runs once. The <see cref="StoreConcurrencyException"/> of the last attempt propagates, unless the attempt
    /// handles it itself.
    /// </summary>
    /// <param name="attemptAsync">The attempt, which receives the state and whether no other attempt follows
    /// it.</param>
    /// <param name="state">The state to pass to <paramref name="attemptAsync"/>.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <typeparam name="TState">The type of the state.</typeparam>
    /// <typeparam name="TResult">The type of the result.</typeparam>
    /// <returns>The result of the attempt that completed.</returns>
    public static async ValueTask<TResult> RunAsync<TState, TResult>(
        Func<TState, bool, CancellationToken, ValueTask<TResult>> attemptAsync,
        TState state,
        CancellationToken cancellationToken
    )
    {
        for (var attempt = 1; ; attempt++)
        {
            var isLastAttempt = attempt >= MaxAttempts;
            try
            {
                return await attemptAsync(state, isLastAttempt, cancellationToken);
            }
            catch (StoreConcurrencyException) when (!isLastAttempt)
            {
                // Another request changed or removed a credential, so the next attempt reads them again.
            }
        }
    }
}
