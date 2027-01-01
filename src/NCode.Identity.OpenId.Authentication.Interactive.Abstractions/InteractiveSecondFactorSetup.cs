// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Buffers;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// Contains what an end user sets a pending second factor up with. It is secret: the surface writes it only into the
/// body of an uncacheable page, and disposing it clears it.
/// </summary>
/// <param name="setupKey">The key the end user types into an authenticator app. The instance owns it.</param>
/// <param name="setupUri">The URI an authenticator app reads, such as from a QR code. The instance owns it.</param>
// See ADR-1567.
[PublicAPI]
public sealed class InteractiveSecondFactorSetup(Secret<char> setupKey, Secret<char> setupUri)
    : IDisposable
{
    /// <summary>
    /// Gets the key the end user types into an authenticator app.
    /// </summary>
    public Secret<char> SetupKey { get; } = setupKey;

    /// <summary>
    /// Gets the URI an authenticator app reads, such as from a QR code.
    /// </summary>
    public Secret<char> SetupUri { get; } = setupUri;

    /// <inheritdoc />
    public void Dispose()
    {
        SetupKey.Dispose();
        SetupUri.Dispose();
    }
}
