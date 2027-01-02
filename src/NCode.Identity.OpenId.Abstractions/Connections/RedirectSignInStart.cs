// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Contains where to send the browser to begin a sign-in with a provider, and what the strategy needs back on the
/// callback.
/// </summary>
// See ADR-1562.
[PublicAPI]
public sealed class RedirectSignInStart
{
    /// <summary>
    /// Gets the absolute address to send the browser to.
    /// </summary>
    public required string RedirectUri { get; init; }

    /// <summary>
    /// Gets the one JSON object the interactive surface keeps encrypted until the callback, such as a nonce and a PKCE
    /// verifier.
    /// </summary>
    public required JsonElement KeptState { get; init; }
}
