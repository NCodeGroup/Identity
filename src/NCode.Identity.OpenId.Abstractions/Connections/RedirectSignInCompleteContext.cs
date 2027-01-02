// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Text.Json;
using JetBrains.Annotations;
using NCode.Identity.OpenId.Contexts;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Contains what a <see cref="IRedirectConnectionStrategy"/> needs to complete a sign-in from its provider's response.
/// </summary>
// See ADR-1562.
[PublicAPI]
public sealed class RedirectSignInCompleteContext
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
    /// Gets the absolute address of the connection's callback.
    /// </summary>
    public required string CallbackUri { get; init; }

    /// <summary>
    /// Gets the JSON object the strategy returned from <see cref="IRedirectConnectionStrategy.BeginAsync"/>.
    /// </summary>
    public required JsonElement KeptState { get; init; }

    /// <summary>
    /// Gets the callback's parameters, each present once.
    /// </summary>
    public required FrozenDictionary<string, string> Parameters { get; init; }
}
