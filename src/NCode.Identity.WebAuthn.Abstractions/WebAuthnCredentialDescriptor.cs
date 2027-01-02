// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.WebAuthn;

/// <summary>
/// Describes a credential that the options of a ceremony name.
/// </summary>
// See ADR-1568.
[PublicAPI]
public sealed class WebAuthnCredentialDescriptor
{
    /// <summary>
    /// Gets the credential identifier.
    /// </summary>
    public required ReadOnlyMemory<byte> Id { get; init; }

    /// <summary>
    /// Gets the transports that the authenticator reported when the credential was registered.
    /// </summary>
    public IReadOnlyList<string> Transports { get; init; } = [];
}
