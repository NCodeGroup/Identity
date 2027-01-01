// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// Describes the outcome of the completion of a second factor: the response is accepted with the authentication methods
/// it proves, or it is refused with the error code the page shows.
/// </summary>
// See ADR-1566.
[PublicAPI]
public sealed class InteractiveSecondFactorCompleteResult
{
    /// <summary>
    /// Creates the result for a response that is accepted.
    /// </summary>
    /// <param name="authenticationMethods">The authentication methods the response proves.</param>
    /// <returns>The <see cref="InteractiveSecondFactorCompleteResult"/> that carries the methods.</returns>
    public static InteractiveSecondFactorCompleteResult Accepted(
        IReadOnlyList<string> authenticationMethods
    )
    {
        ArgumentNullException.ThrowIfNull(authenticationMethods);
        return new InteractiveSecondFactorCompleteResult(authenticationMethods, null);
    }

    /// <summary>
    /// Creates the result for a response that the kind refuses.
    /// </summary>
    /// <param name="error">
    /// The code that names the reason, one of the <see cref="InteractiveSecondFactorErrors"/> or a code of the kind.
    /// </param>
    /// <returns>The <see cref="InteractiveSecondFactorCompleteResult"/> that is refused with the error code.</returns>
    public static InteractiveSecondFactorCompleteResult Refused(string error)
    {
        ArgumentException.ThrowIfNullOrEmpty(error);
        return new InteractiveSecondFactorCompleteResult([], error);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="InteractiveSecondFactorCompleteResult"/> class.
    /// <see cref="Accepted"/> passes the proven methods and no error, and <see cref="Refused"/> passes no methods and
    /// the error.
    /// </summary>
    /// <param name="authenticationMethods">The authentication methods the response proves.</param>
    /// <param name="error">The code that names the reason, or <see langword="null"/> when it is accepted.</param>
    private InteractiveSecondFactorCompleteResult(
        IReadOnlyList<string> authenticationMethods,
        string? error
    )
    {
        AuthenticationMethods = authenticationMethods;
        Error = error;
    }

    /// <summary>
    /// Gets the authentication methods the response proves, or an empty list when it is refused.
    /// </summary>
    public IReadOnlyList<string> AuthenticationMethods { get; }

    /// <summary>
    /// Gets the code that names the reason the response is refused, or <see langword="null"/> when it is accepted.
    /// </summary>
    public string? Error { get; }

    /// <summary>
    /// Gets a value indicating whether the response is accepted.
    /// </summary>
    [MemberNotNullWhen(false, nameof(Error))]
    public bool IsAccepted => Error is null;
}
