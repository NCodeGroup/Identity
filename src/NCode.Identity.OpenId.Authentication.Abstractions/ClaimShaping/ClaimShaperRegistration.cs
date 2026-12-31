// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Authentication.ClaimShaping;

/// <summary>
/// Describes one registered claim shaper: its name, the stages it runs at, the shapers it runs before and after, and
/// the type that implements it.
/// </summary>
// See ADR-1570.
[PublicAPI]
public sealed class ClaimShaperRegistration
{
    /// <summary>
    /// Gets the name that identifies the shaper.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// Gets the names of the stages the shaper runs at, from <see cref="ClaimShapingStages"/>.
    /// </summary>
    public required IReadOnlyList<string> Stages { get; init; }

    /// <summary>
    /// Gets the names of the registered shapers this shaper runs before, at every stage they share.
    /// </summary>
    public IReadOnlyList<string> Before { get; init; } = [];

    /// <summary>
    /// Gets the names of the registered shapers this shaper runs after, at every stage they share.
    /// </summary>
    public IReadOnlyList<string> After { get; init; } = [];

    /// <summary>
    /// Gets a value that indicates whether the shaper applies even when the <c>claim_shapers</c> setting leaves it out.
    /// </summary>
    public bool IsRequired { get; init; }

    /// <summary>
    /// Gets the type that implements <see cref="IClaimShaper"/> for the shaper.
    /// </summary>
    public required Type ShaperType { get; init; }
}
