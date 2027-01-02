// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Identity.OpenId.Contexts;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Contains what a <see cref="IRedirectConnectionStrategy"/> needs to begin a sign-in with its provider.
/// </summary>
// See ADR-1562.
[PublicAPI]
public sealed class RedirectSignInBeginContext
{
    /// <summary>
    /// Gets the <see cref="OpenIdContext"/> of the request.
    /// </summary>
    public required OpenIdContext OpenIdContext { get; init; }

    /// <summary>
    /// Gets the connection the sign-in goes through.
    /// </summary>
    public required ResolvedConnection Connection { get; init; }

    /// <summary>
    /// Gets the absolute address of the connection's callback, which the provider sends the browser back to.
    /// </summary>
    public required string CallbackUri { get; init; }

    /// <summary>
    /// Gets the state that the provider returns to the callback.
    /// </summary>
    public required string State { get; init; }

    /// <summary>
    /// Gets a value indicating whether the parked request asks for <c>prompt=login</c>, so the provider asks the user
    /// to authenticate again.
    /// </summary>
    public bool ForceAuthentication { get; init; }

    /// <summary>
    /// Gets the maximum age of the user's authentication the parked request allows, or <see langword="null"/> when it
    /// sets none.
    /// </summary>
    public TimeSpan? MaxAge { get; init; }
}
