// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using System.Text.Json;
using JetBrains.Annotations;
using NCode.Identity.OpenId.Connections;

namespace NCode.Identity.OpenId.Authentication.Connections;

/// <summary>
/// Contains the outcome of validating a presented token: the connection that issued it, the principal it asserts and
/// its payload, or why it was refused.
/// </summary>
// See ADR-1565.
[PublicAPI]
public sealed class PresentedTokenValidationResult
{
    private PresentedTokenValidationResult() { }

    /// <summary>
    /// Creates a result for a token that is valid.
    /// </summary>
    /// <param name="connection">The <see cref="ResolvedConnection"/> that issued the token.</param>
    /// <param name="principal">The principal <see cref="IUpstreamPrincipalFactory"/> built from the token, whose
    /// subject is not yet resolved.</param>
    /// <param name="payload">The verified payload of the token.</param>
    /// <returns>The successful <see cref="PresentedTokenValidationResult"/>.</returns>
    public static PresentedTokenValidationResult Success(
        ResolvedConnection connection,
        ClaimsPrincipal principal,
        JsonElement payload
    )
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(principal);
        return new PresentedTokenValidationResult
        {
            Connection = connection,
            Principal = principal,
            Payload = payload,
        };
    }

    /// <summary>
    /// Creates a result for a token that is refused.
    /// </summary>
    /// <param name="reason">Why the token was refused. It is for the audit trail and never reaches a caller.</param>
    /// <param name="connection">The connection the token was matched to, or <see langword="null"/> when none
    /// was.</param>
    /// <returns>The failed <see cref="PresentedTokenValidationResult"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is <see langword="null"/> or empty.</exception>
    public static PresentedTokenValidationResult Fail(string reason, ResolvedConnection? connection)
    {
        ArgumentException.ThrowIfNullOrEmpty(reason);
        return new PresentedTokenValidationResult
        {
            FailureReason = reason,
            Connection = connection,
        };
    }

    /// <summary>
    /// Gets the connection that issued the token, or the connection the token was matched to when it is refused, or
    /// <see langword="null"/> when none was.
    /// </summary>
    public ResolvedConnection? Connection { get; private init; }

    /// <summary>
    /// Gets the principal the token asserts, or <see langword="null"/> when it is refused. Its subject is not yet
    /// resolved.
    /// </summary>
    public ClaimsPrincipal? Principal { get; private init; }

    /// <summary>
    /// Gets the verified payload of the token. It is the default <see cref="JsonElement"/> when the token is refused.
    /// </summary>
    public JsonElement Payload { get; private init; }

    /// <summary>
    /// Gets why the token was refused, or <see langword="null"/> when it is valid.
    /// </summary>
    public string? FailureReason { get; private init; }

    /// <summary>
    /// Gets a value indicating whether the token is valid.
    /// </summary>
    [MemberNotNullWhen(true, nameof(Connection))]
    [MemberNotNullWhen(true, nameof(Principal))]
    [MemberNotNullWhen(false, nameof(FailureReason))]
    public bool IsValid => Principal is not null;
}
