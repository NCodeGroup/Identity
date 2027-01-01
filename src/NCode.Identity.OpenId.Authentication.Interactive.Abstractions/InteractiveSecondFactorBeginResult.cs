// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// Describes the outcome of the start of a second-factor challenge: the challenge is accepted with the handle of its
/// flow, or it is refused with the error code the page shows.
/// </summary>
// See ADR-1566.
[PublicAPI]
public sealed class InteractiveSecondFactorBeginResult
{
    /// <summary>
    /// Creates the result for a challenge that is accepted.
    /// </summary>
    /// <param name="flowId">The handle of the flow that the page presents back with the response.</param>
    /// <param name="isDelivered">Whether the kind sent something to the end user, such as a mail.</param>
    /// <returns>The <see cref="InteractiveSecondFactorBeginResult"/> that carries the handle.</returns>
    public static InteractiveSecondFactorBeginResult Accepted(string flowId, bool isDelivered)
    {
        ArgumentException.ThrowIfNullOrEmpty(flowId);
        return new InteractiveSecondFactorBeginResult(flowId, isDelivered, null);
    }

    /// <summary>
    /// Creates the result for a challenge that the kind refuses.
    /// </summary>
    /// <param name="error">
    /// The code that names the reason, one of the <see cref="InteractiveSecondFactorErrors"/> or a code of the kind.
    /// </param>
    /// <returns>The <see cref="InteractiveSecondFactorBeginResult"/> that is refused with the error code.</returns>
    public static InteractiveSecondFactorBeginResult Refused(string error)
    {
        ArgumentException.ThrowIfNullOrEmpty(error);
        return new InteractiveSecondFactorBeginResult(null, false, error);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="InteractiveSecondFactorBeginResult"/> class. <see cref="Accepted"/>
    /// passes the flow handle and no error, and <see cref="Refused"/> passes no handle, no delivery and the error.
    /// </summary>
    /// <param name="flowId">The handle of the flow, or <see langword="null"/> when the challenge is refused.</param>
    /// <param name="isDelivered">Whether the kind sent something to the end user.</param>
    /// <param name="error">The code that names the reason, or <see langword="null"/> when it is accepted.</param>
    private InteractiveSecondFactorBeginResult(string? flowId, bool isDelivered, string? error)
    {
        FlowId = flowId;
        IsDelivered = isDelivered;
        Error = error;
    }

    /// <summary>
    /// Gets the handle of the flow, or <see langword="null"/> when the challenge is refused.
    /// </summary>
    public string? FlowId { get; }

    /// <summary>
    /// Gets a value indicating whether the kind sent something to the end user, such as a mail.
    /// </summary>
    public bool IsDelivered { get; }

    /// <summary>
    /// Gets the code that names the reason the challenge is refused, or <see langword="null"/> when it is accepted.
    /// </summary>
    public string? Error { get; }

    /// <summary>
    /// Gets a value indicating whether the challenge is accepted.
    /// </summary>
    [MemberNotNullWhen(true, nameof(FlowId))]
    [MemberNotNullWhen(false, nameof(Error))]
    public bool IsAccepted => Error is null;
}
