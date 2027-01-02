// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.WebAuthn;

/// <summary>
/// Describes the relying party of a WebAuthn ceremony.
/// </summary>
// See ADR-1568.
[PublicAPI]
public sealed class WebAuthnRelyingParty
{
    /// <summary>
    /// Gets the relying party identifier (RP ID).
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// Gets the name of the relying party that the authenticator shows.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// Gets the one origin that the ceremony accepts.
    /// </summary>
    public required string Origin { get; init; }
}
