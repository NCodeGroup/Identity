// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using JetBrains.Annotations;
using NCode.Identity.OpenId.Contexts;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Represents a connection strategy whose provider issues tokens that a client can present to this server, such as a
/// <c>subject_token</c> or a JWT bearer assertion. The strategy tells which of its connections issued a token and
/// verifies the token; it never decides whether a use or a client is allowed, which the presented-token validator does
/// from <see cref="GetPresentedTokenOptions"/>.
/// </summary>
// See ADR-1565.
[PublicAPI]
public interface IPresentedTokenStrategy : IConnectionStrategy
{
    /// <summary>
    /// Gets the RFC 8693 token type identifiers of the tokens the strategy validates, such as
    /// <c>urn:ietf:params:oauth:token-type:jwt</c>.
    /// </summary>
    IReadOnlyCollection<string> TokenTypeIdentifiers { get; }

    /// <summary>
    /// Reads the issuer a token names, without verifying the token.
    /// </summary>
    /// <param name="token">The encoded token.</param>
    /// <param name="issuer">The <c>iss</c> of the token when this method returns <see langword="true"/>.</param>
    /// <returns>
    /// <see langword="true"/> when the token is a JWS that names an issuer; <see langword="false"/> for an encrypted
    /// token or anything that cannot be read. The issuer only selects a connection, and is trusted for nothing else.
    /// </returns>
    bool TryReadIssuer(string token, [NotNullWhen(true)] out string? issuer);

    /// <summary>
    /// Determines whether a connection of the strategy, from its options, is the one an issuer names.
    /// </summary>
    /// <param name="options">The options of the connection.</param>
    /// <param name="issuer">The issuer a token names.</param>
    /// <returns><see langword="true"/> when the connection's provider issues tokens under
    /// <paramref name="issuer"/>.</returns>
    bool NamesIssuer(JsonElement options, string issuer);

    /// <summary>
    /// Reads the <c>presented_tokens</c> option of a connection.
    /// </summary>
    /// <param name="options">The options of the connection.</param>
    /// <returns>The <see cref="PresentedTokenOptions"/> of the connection, which are empty when the options hold
    /// none.</returns>
    PresentedTokenOptions GetPresentedTokenOptions(JsonElement options);

    /// <summary>
    /// Validates a token the connection's provider issued. It verifies the signature with the connection's keys alone
    /// and the times within <paramref name="clockSkew"/>.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> associated with the current HTTP request.</param>
    /// <param name="connection">The <see cref="ResolvedConnection"/> that issued the token.</param>
    /// <param name="token">The encoded token.</param>
    /// <param name="clockSkew">The leeway allowed when the token's times are compared with the current time: the
    /// effective <c>clock_skew</c> of the client that presents the token.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> to observe.</param>
    /// <returns>The <see cref="PresentedTokenStrategyResult"/> of the token.</returns>
    ValueTask<PresentedTokenStrategyResult> ValidateAsync(
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        string token,
        TimeSpan clockSkew,
        CancellationToken cancellationToken
    );
}
