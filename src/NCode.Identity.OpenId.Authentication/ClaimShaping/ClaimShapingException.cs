// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Authentication.ClaimShaping;

/// <summary>
/// The exception that is thrown when a claim shaper fails or runs past its bound, so the token or response is not
/// issued with claims the shaper left half changed.
/// </summary>
// See ADR-1570.
internal sealed class ClaimShapingException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ClaimShapingException"/> class.
    /// </summary>
    /// <param name="shaperName">The name of the shaper that failed.</param>
    /// <param name="stage">The stage the shaper failed at.</param>
    /// <param name="innerException">The failure of the shaper, when it threw.</param>
    public ClaimShapingException(string shaperName, string stage, Exception? innerException)
        : base($"The claim shaper '{shaperName}' failed at the '{stage}' stage.", innerException)
    {
        ShaperName = shaperName;
        Stage = stage;
    }

    /// <summary>
    /// Gets the name of the shaper that failed.
    /// </summary>
    public string ShaperName { get; }

    /// <summary>
    /// Gets the stage the shaper failed at.
    /// </summary>
    public string Stage { get; }
}
