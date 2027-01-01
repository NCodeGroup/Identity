// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// Describes a recent proof of the end user of a session: what they proved in the last five minutes, and the second
/// factor that waits for their response, if any.
/// </summary>
/// <param name="ExpiresWhen">The instant the proof ends, which nothing extends.</param>
/// <param name="HasFactor">Whether a second factor that raises the authentication context completed the proof.</param>
/// <param name="PendingKind">The kind of the second factor the end user was asked for, or
/// <see langword="null"/>.</param>
/// <param name="PendingFlowId">The handle of that factor's challenge, or <see langword="null"/>.</param>
// See ADR-1566.
internal sealed record InteractiveSessionProof(
    DateTimeOffset ExpiresWhen,
    bool HasFactor,
    string? PendingKind = null,
    string? PendingFlowId = null
);
