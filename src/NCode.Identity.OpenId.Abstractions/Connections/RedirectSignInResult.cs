// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Contains the outcome of completing a redirect sign-in: what the provider asserted, or why it failed.
/// </summary>
// See ADR-1562.
[PublicAPI]
public sealed class RedirectSignInResult
{
    private RedirectSignInResult() { }

    /// <summary>
    /// Creates a result for a sign-in the provider asserted.
    /// </summary>
    /// <param name="identity">The <see cref="UpstreamIdentity"/> the provider asserted.</param>
    /// <returns>The successful <see cref="RedirectSignInResult"/>.</returns>
    public static RedirectSignInResult Success(UpstreamIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        return new RedirectSignInResult { Identity = identity };
    }

    /// <summary>
    /// Creates a result for a sign-in that failed.
    /// </summary>
    /// <param name="failureReason">One of the <see cref="RedirectSignInFailureReasons"/> values.</param>
    /// <returns>The failed <see cref="RedirectSignInResult"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="failureReason"/> is <see langword="null"/> or
    /// empty.</exception>
    public static RedirectSignInResult Fail(string failureReason)
    {
        ArgumentException.ThrowIfNullOrEmpty(failureReason);
        return new RedirectSignInResult { FailureReason = failureReason };
    }

    /// <summary>
    /// Gets what the provider asserted, or <see langword="null"/> when the sign-in failed.
    /// </summary>
    public UpstreamIdentity? Identity { get; private init; }

    /// <summary>
    /// Gets why the sign-in failed, or <see langword="null"/> when it succeeded.
    /// </summary>
    public string? FailureReason { get; private init; }

    /// <summary>
    /// Gets a value indicating whether the sign-in succeeded.
    /// </summary>
    [MemberNotNullWhen(true, nameof(Identity))]
    [MemberNotNullWhen(false, nameof(FailureReason))]
    public bool IsSuccess => Identity is not null;
}
