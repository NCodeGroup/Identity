// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using JetBrains.Annotations;
using NCode.Buffers;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// A second-factor kind that the interactive sign-in asks the end user for after the first factor. Each kind registers
/// one implementation, and the <see cref="IInteractiveSecondFactorCatalog"/> orders them.
/// </summary>
// See ADR-1566.
[PublicAPI]
public interface IInteractiveSecondFactor
{
    /// <summary>
    /// Gets the name of the kind, such as one of the <see cref="SecondFactorKinds"/>.
    /// </summary>
    string Kind { get; }

    /// <summary>
    /// Gets the position of the kind among the kinds the page offers; a lower value comes first.
    /// </summary>
    int Order { get; }

    /// <summary>
    /// Gets a value indicating whether the kind needs script in the browser to complete.
    /// </summary>
    bool RequiresScript { get; }

    /// <summary>
    /// Gets a value indicating whether the kind satisfies the second factor without a first factor before it.
    /// </summary>
    bool IsStandalone { get; }

    /// <summary>
    /// Gets a value indicating whether completing the kind raises the authentication context of the sign-in.
    /// </summary>
    bool RaisesAuthenticationContext { get; }

    /// <summary>
    /// Gets the <c>amr</c> values that a completed factor of the kind adds to the sign-in.
    /// </summary>
    // See ADR-1566.
    IReadOnlyList<string> AuthenticationMethods { get; }

    /// <summary>
    /// Gets whether the connection's settings leave the kind on. The credentials of a kind that is off are kept and
    /// count as not held.
    /// </summary>
    /// <param name="connection">The <see cref="ResolvedConnection"/> that signs the end user in.</param>
    /// <returns><see langword="true"/> when the kind is on; otherwise, <see langword="false"/>.</returns>
    bool IsEnabled(ResolvedConnection connection);

    /// <summary>
    /// Gets the label of the kind on the chooser page, in the language of a locale.
    /// </summary>
    /// <param name="locale">The <see cref="InteractiveLocale"/> whose messages word the label.</param>
    /// <returns>The label of the kind.</returns>
    string GetDisplayName(InteractiveLocale locale);

    /// <summary>
    /// Gets what the kind holds for the account of the principal and whether the end user can complete it now.
    /// </summary>
    /// <param name="openIdContext">The resolved <see cref="OpenIdContext"/> whose tenant scopes the account
    /// lookup.</param>
    /// <param name="connection">The <see cref="ResolvedConnection"/> that signs the end user in.</param>
    /// <param name="principal">The <see cref="ClaimsPrincipal"/> of the end user whose first factor is
    /// verified.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>The <see cref="InteractiveSecondFactorState"/> of the kind for the account.</returns>
    ValueTask<InteractiveSecondFactorState> GetStateAsync(
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Starts the challenge of the kind, such as by mailing a code, and reports the handle of the flow.
    /// </summary>
    /// <param name="openIdContext">The resolved <see cref="OpenIdContext"/> whose tenant scopes the account
    /// lookup.</param>
    /// <param name="connection">The <see cref="ResolvedConnection"/> that signs the end user in.</param>
    /// <param name="principal">The <see cref="ClaimsPrincipal"/> of the end user whose first factor is
    /// verified.</param>
    /// <param name="locale">The <see cref="InteractiveLocale"/> whose messages word anything the kind sends.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>
    /// The <see cref="InteractiveSecondFactorBeginResult"/> that carries the flow's handle, or the error code that
    /// refused the challenge.
    /// </returns>
    ValueTask<InteractiveSecondFactorBeginResult> BeginAsync(
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        ClaimsPrincipal principal,
        InteractiveLocale locale,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Gets the JSON that the script of a page passes to the browser for the flow that <see cref="BeginAsync"/>
    /// started.
    /// </summary>
    /// <param name="openIdContext">The resolved <see cref="OpenIdContext"/> whose tenant scopes the account
    /// lookup.</param>
    /// <param name="connection">The <see cref="ResolvedConnection"/> that signs the end user in.</param>
    /// <param name="principal">The <see cref="ClaimsPrincipal"/> of the end user whose first factor is
    /// verified.</param>
    /// <param name="flowId">The handle that <see cref="BeginAsync"/> reported.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>
    /// The JSON options for the browser, or <see langword="null"/> for a kind that needs no script or a flow that
    /// ended.
    /// </returns>
    // See ADR-1566.
    ValueTask<string?> GetScriptOptionsOrDefaultAsync(
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        ClaimsPrincipal principal,
        string flowId,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Completes the challenge of the kind with the response of the end user.
    /// </summary>
    /// <param name="openIdContext">The resolved <see cref="OpenIdContext"/> whose tenant scopes the account
    /// lookup.</param>
    /// <param name="connection">The <see cref="ResolvedConnection"/> that signs the end user in.</param>
    /// <param name="principal">The <see cref="ClaimsPrincipal"/> of the end user whose first factor is
    /// verified.</param>
    /// <param name="flowId">The handle that <see cref="BeginAsync"/> reported.</param>
    /// <param name="response">The response of the end user, such as the code. The caller owns and disposes it.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>
    /// The <see cref="InteractiveSecondFactorCompleteResult"/> that carries the authentication methods the response
    /// proves, or the error code that refused it.
    /// </returns>
    ValueTask<InteractiveSecondFactorCompleteResult> CompleteAsync(
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        ClaimsPrincipal principal,
        string flowId,
        Secret<char> response,
        CancellationToken cancellationToken
    );
}
