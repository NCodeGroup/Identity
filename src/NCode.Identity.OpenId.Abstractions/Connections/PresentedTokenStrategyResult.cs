// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Contains the outcome of validating a token an upstream provider issued: what the provider asserted and the token's
/// verified header and payload, or why the token was refused.
/// </summary>
// See ADR-1565.
[PublicAPI]
public sealed class PresentedTokenStrategyResult
{
    private PresentedTokenStrategyResult() { }

    /// <summary>
    /// Creates a result for a token that is valid.
    /// </summary>
    /// <param name="identity">The <see cref="UpstreamIdentity"/> the token asserts.</param>
    /// <param name="header">The verified JOSE header of the token.</param>
    /// <param name="payload">The verified payload of the token.</param>
    /// <returns>The successful <see cref="PresentedTokenStrategyResult"/>.</returns>
    public static PresentedTokenStrategyResult Success(
        UpstreamIdentity identity,
        JsonElement header,
        JsonElement payload
    )
    {
        ArgumentNullException.ThrowIfNull(identity);
        return new PresentedTokenStrategyResult
        {
            Identity = identity,
            Header = header,
            Payload = payload,
        };
    }

    /// <summary>
    /// Creates a result for a token that is refused.
    /// </summary>
    /// <param name="reason">Why the token was refused. It is for the audit trail and never reaches a caller.</param>
    /// <returns>The failed <see cref="PresentedTokenStrategyResult"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is <see langword="null"/> or empty.</exception>
    public static PresentedTokenStrategyResult Fail(string reason)
    {
        ArgumentException.ThrowIfNullOrEmpty(reason);
        return new PresentedTokenStrategyResult { FailureReason = reason };
    }

    /// <summary>
    /// Gets what the token asserts, or <see langword="null"/> when it is refused.
    /// </summary>
    public UpstreamIdentity? Identity { get; private init; }

    /// <summary>
    /// Gets the verified JOSE header of the token. It is the default <see cref="JsonElement"/> when the token is
    /// refused.
    /// </summary>
    public JsonElement Header { get; private init; }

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
    [MemberNotNullWhen(true, nameof(Identity))]
    [MemberNotNullWhen(false, nameof(FailureReason))]
    public bool IsValid => Identity is not null;
}
