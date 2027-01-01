// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Contexts;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// Keeps the recent proof of each session's end user, which a change of second factors needs.
/// </summary>
// See ADR-1566.
internal interface IInteractiveSessionProofs
{
    /// <summary>
    /// Starts a proof of five minutes for a session, in place of any it has.
    /// </summary>
    /// <param name="openIdContext">The context of the request, whose tenant holds the session.</param>
    /// <param name="sessionId">The identifier of the session.</param>
    /// <param name="hasFactor">Whether a second factor that raises the authentication context completed the
    /// proof.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    /// <exception cref="InvalidOperationException">Other requests kept changing the proof, so it is not
    /// written.</exception>
    ValueTask StartAsync(
        OpenIdContext openIdContext,
        string sessionId,
        bool hasFactor,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Gets the proof of a session.
    /// </summary>
    /// <param name="openIdContext">The context of the request, whose tenant holds the session.</param>
    /// <param name="sessionId">The identifier of the session.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The proof, or <see langword="null"/> when the session has none that hasn't ended.</returns>
    ValueTask<InteractiveSessionProof?> GetOrDefaultAsync(
        OpenIdContext openIdContext,
        string sessionId,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Changes the proof of a session without extending it. A session whose proof has ended keeps none.
    /// </summary>
    /// <param name="openIdContext">The context of the request, whose tenant holds the session.</param>
    /// <param name="sessionId">The identifier of the session.</param>
    /// <param name="update">The function that returns the changed proof from the stored one. It runs again when another
    /// request changed the proof at the same time.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    /// <exception cref="InvalidOperationException">Other requests kept changing the proof, so it is not
    /// written.</exception>
    ValueTask UpdateAsync(
        OpenIdContext openIdContext,
        string sessionId,
        Func<InteractiveSessionProof, InteractiveSessionProof> update,
        CancellationToken cancellationToken
    );
}
