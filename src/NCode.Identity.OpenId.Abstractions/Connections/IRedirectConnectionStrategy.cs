// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Represents a connection strategy whose provider signs the user in on its own pages. The interactive surface sends
/// the browser to the provider and completes the sign-in on the connection's callback. A strategy never reads a cookie,
/// a session or the coordination store: it returns what the provider asserted, never a principal.
/// </summary>
// See ADR-1562.
[PublicAPI]
public interface IRedirectConnectionStrategy : IConnectionStrategy
{
    /// <summary>
    /// Gets the name of the callback parameter that carries the state back, such as <c>state</c>.
    /// </summary>
    string StateParameterName { get; }

    /// <summary>
    /// Gets a value indicating whether the callback accepts a form post besides a redirect with <c>GET</c>.
    /// </summary>
    bool AcceptsFormPost { get; }

    /// <summary>
    /// Begins a sign-in with the provider.
    /// </summary>
    /// <param name="context">The <see cref="RedirectSignInBeginContext"/> that describes the sign-in.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> to observe.</param>
    /// <returns>The <see cref="RedirectSignInStart"/> with the address to send the browser to.</returns>
    /// <exception cref="InvalidOperationException">
    /// The connection cannot begin a sign-in now, such as when its options are invalid or its provider is unavailable;
    /// the server logs the exception and sends the browser back to the login page.
    /// </exception>
    ValueTask<RedirectSignInStart> BeginAsync(
        RedirectSignInBeginContext context,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Completes a sign-in from the provider's response to the callback.
    /// </summary>
    /// <param name="context">The <see cref="RedirectSignInCompleteContext"/> that holds the callback.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> to observe.</param>
    /// <returns>The <see cref="RedirectSignInResult"/> with what the provider asserted, or why it failed.</returns>
    /// <exception cref="InvalidOperationException">
    /// The connection cannot complete a sign-in now, such as when its options are invalid; the server logs the
    /// exception and sends the browser back to the login page.
    /// </exception>
    ValueTask<RedirectSignInResult> CompleteAsync(
        RedirectSignInCompleteContext context,
        CancellationToken cancellationToken
    );
}
