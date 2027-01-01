// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// Describes how far the recent proof of a session's end user goes toward a change of their second factors.
/// </summary>
/// <param name="Proof">The recent proof, or <see langword="null"/> when the end user has to confirm their password
/// first.</param>
/// <param name="IsComplete">Whether the proof is enough to change the second factors.</param>
/// <param name="Completable">The second factors that the end user can complete the proof with, in the catalog's order;
/// empty when there is no proof, when it is complete, or when none of them can be completed now.</param>
// See ADR-1566.
internal readonly record struct InteractiveProofStatus(
    InteractiveSessionProof? Proof,
    bool IsComplete,
    IReadOnlyList<IInteractiveSecondFactor> Completable
);
