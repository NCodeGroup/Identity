// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Authentication.ClaimShaping;

/// <summary>
/// Collects what a host states about a claim shaper as it registers it: the stages the shaper runs at and the shapers
/// it runs before and after.
/// </summary>
// See ADR-1570.
[PublicAPI]
public sealed class ClaimShaperOptions
{
    /// <summary>
    /// Gets the names of the stages the shaper runs at, from <see cref="ClaimShapingStages"/>.
    /// </summary>
    public ICollection<string> Stages { get; } = new List<string>();

    /// <summary>
    /// Gets the names of the registered shapers this shaper runs before, at every stage they share.
    /// </summary>
    public ICollection<string> Before { get; } = new List<string>();

    /// <summary>
    /// Gets the names of the registered shapers this shaper runs after, at every stage they share.
    /// </summary>
    public ICollection<string> After { get; } = new List<string>();

    /// <summary>
    /// Gets or sets a value that indicates whether the shaper applies even when the <c>claim_shapers</c> setting leaves
    /// it out.
    /// </summary>
    public bool IsRequired { get; set; }
}
