// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Authentication.ClaimShaping;

/// <summary>
/// Holds the registered claim shapers, validated as a set, and the order they run in at each stage.
/// </summary>
// See ADR-1570.
[PublicAPI]
public interface IClaimShaperCatalog
{
    /// <summary>
    /// Gets every registered claim shaper, in the order the relations between them declare, ties broken by registration
    /// order.
    /// </summary>
    IReadOnlyList<ClaimShaperRegistration> Registrations { get; }

    /// <summary>
    /// Gets the claim shapers that run at a stage, in the order they run.
    /// </summary>
    /// <param name="stage">The stage, from <see cref="ClaimShapingStages"/>.</param>
    /// <returns>The shapers that serve the stage, in order, or an empty list when none does.</returns>
    IReadOnlyList<ClaimShaperRegistration> GetOrder(string stage);

    /// <summary>
    /// Gets the claim shapers that run at a stage and apply to a selection, in the order they run.
    /// </summary>
    /// <param name="stage">The stage, from <see cref="ClaimShapingStages"/>.</param>
    /// <param name="selection">The names of the shapers that apply, or <see langword="null"/> when every registered
    /// shaper does.</param>
    /// <returns>The shapers that serve the stage and are required or named by the selection, in order.</returns>
    IReadOnlyList<ClaimShaperRegistration> GetApplying(
        string stage,
        IReadOnlyCollection<string>? selection
    );
}
