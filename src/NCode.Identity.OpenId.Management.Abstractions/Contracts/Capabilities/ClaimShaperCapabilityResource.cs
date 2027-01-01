// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Management.Contracts.Capabilities;

/// <summary>
/// Describes a single registered claim shaper: the stages it runs at, the place it takes at each stage and whether it
/// applies when a selection leaves it out, so that management clients can offer the shapers a client may select from
/// server discovery.
/// </summary>
[PublicAPI]
[ExcludeFromCodeCoverage]
public sealed class ClaimShaperCapabilityResource
{
    /// <summary>
    /// Gets the name that identifies the shaper, as the <c>claim_shapers</c> setting names it.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// Gets the names of the stages the shaper runs at.
    /// </summary>
    public required IReadOnlyList<string> Stages { get; init; }

    /// <summary>
    /// Gets the zero-based place the shaper takes in the order it runs in, by stage name.
    /// </summary>
    public required IReadOnlyDictionary<string, int> Order { get; init; }

    /// <summary>
    /// Gets a value indicating whether the shaper applies even when the <c>claim_shapers</c> setting leaves it out.
    /// </summary>
    public required bool IsRequired { get; init; }
}
