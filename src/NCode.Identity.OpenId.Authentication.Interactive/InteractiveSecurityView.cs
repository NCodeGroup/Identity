// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// The content of the security page: the second factors the end user holds and the kinds they can add.
/// </summary>
internal sealed record InteractiveSecurityView
{
    /// <summary>
    /// Gets the second factors the end user holds, in the order they were enrolled.
    /// </summary>
    public required IReadOnlyList<InteractiveSecurityFactor> Factors { get; init; }

    /// <summary>
    /// Gets the kinds the end user can add a second factor of.
    /// </summary>
    public required IReadOnlyList<InteractiveSecondFactorOption> Kinds { get; init; }

    /// <summary>
    /// Gets a value indicating whether the end user holds a second factor but no recovery codes, and can generate
    /// them.
    /// </summary>
    public bool IsMissingRecoveryCodes { get; init; }
}
