// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Buffers;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// Contains what an end user sets a pending second factor up with: either a setup key and a setup URI, or the options a
/// page's script passes to the browser. The key and the URI are secret: the surface writes them only into the body of
/// an uncacheable page, and disposing the setup clears them.
/// </summary>
// See ADR-1567.
[PublicAPI]
public sealed class InteractiveSecondFactorSetup : IDisposable
{
    /// <summary>
    /// Initializes a setup that holds a key and a URI.
    /// </summary>
    /// <param name="setupKey">The key the end user types into an authenticator app. The instance owns it.</param>
    /// <param name="setupUri">The URI an authenticator app reads, such as from a QR code. The instance owns it.</param>
    public InteractiveSecondFactorSetup(Secret<char> setupKey, Secret<char> setupUri)
    {
        SetupKey = setupKey;
        SetupUri = setupUri;
    }

    /// <summary>
    /// Initializes a setup that holds the options a page's script passes to the browser.
    /// </summary>
    /// <param name="scriptOptions">The JSON a page's script passes to the browser's credentials API.</param>
    public InteractiveSecondFactorSetup(string scriptOptions)
    {
        ScriptOptions = scriptOptions;
    }

    /// <summary>
    /// Gets the key the end user types into an authenticator app, or <see langword="null"/> when the setup holds script
    /// options.
    /// </summary>
    public Secret<char>? SetupKey { get; }

    /// <summary>
    /// Gets the URI an authenticator app reads, such as from a QR code, or <see langword="null"/> when the setup holds
    /// script options.
    /// </summary>
    public Secret<char>? SetupUri { get; }

    /// <summary>
    /// Gets the JSON a page's script passes to the browser's credentials API, or <see langword="null"/> when the setup
    /// holds a key and a URI. It is not secret.
    /// </summary>
    public string? ScriptOptions { get; }

    /// <inheritdoc />
    public void Dispose()
    {
        SetupKey?.Dispose();
        SetupUri?.Dispose();
    }
}
