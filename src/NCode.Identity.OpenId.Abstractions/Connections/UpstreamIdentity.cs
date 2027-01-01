// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Security.Claims;
using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Contains what an upstream provider asserted about a user, as the strategy of a connection read it from a response,
/// token or assertion it validated. <see cref="IUpstreamPrincipalFactory"/> turns it into a principal.
/// </summary>
// See ADR-1564.
[PublicAPI]
public sealed class UpstreamIdentity
{
    /// <summary>
    /// Gets the subject exactly as the provider issued it, such as the <c>sub</c> of an ID token. It identifies the
    /// user within the connection alone.
    /// </summary>
    public required string Subject { get; init; }

    /// <summary>
    /// Gets the issuer the provider names itself by, recorded for audit and display, or <see langword="null"/> when it
    /// names none. It is never a claim of the principal.
    /// </summary>
    public required string? Issuer { get; init; }

    /// <summary>
    /// Gets the claims the provider asserted, a claim of several values as several claims.
    /// </summary>
    public required ImmutableArray<Claim> Claims { get; init; }

    /// <summary>
    /// Gets the claim mapping of the connection, which the strategy reads from the connection's options. It is an empty
    /// mapping when the options hold none.
    /// </summary>
    public required ConnectionClaimMapping ClaimMapping { get; init; }

    /// <summary>
    /// Gets the strategy's default mapping, each claim type with the upstream claim types it is read from, which
    /// applies when <see cref="ClaimMapping"/> lists no claims of its own. The identity keeps its own copy, in the
    /// order of the entries it is given, and compares claim types ordinally.
    /// </summary>
    public required IReadOnlyDictionary<string, ImmutableArray<string>> DefaultClaims
    {
        get;
        init
        {
            var claims = new OrderedDictionary<string, ImmutableArray<string>>(
                value,
                StringComparer.Ordinal
            );
            field = new ReadOnlyDictionary<string, ImmutableArray<string>>(claims);
        }
    }

    /// <summary>
    /// Gets the time the provider authenticated the user, or <see langword="null"/> when it asserts none.
    /// </summary>
    public DateTimeOffset? AuthenticationTime { get; init; }

    /// <summary>
    /// Gets the methods the provider authenticated the user with, as <c>amr</c> values. It is empty when the provider
    /// asserts none.
    /// </summary>
    public ImmutableArray<string> AuthenticationMethods { get; init; } = [];

    /// <summary>
    /// Gets the time the user's session with the provider ends, or <see langword="null"/> when the provider asserts
    /// none. A session created from the identity ends no later.
    /// </summary>
    public DateTimeOffset? SessionEndTime { get; init; }
}
