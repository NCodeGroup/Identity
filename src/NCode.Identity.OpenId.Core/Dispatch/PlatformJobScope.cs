// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Dispatch;

/// <summary>
/// Provides the scope in which a job of the platform runs, which establishes no tenant scope and so has nothing to end.
/// </summary>
// See ADR-1558.
internal sealed class PlatformJobScope : IDisposable
{
    /// <summary>
    /// Gets the shared <see cref="PlatformJobScope"/>.
    /// </summary>
    public static PlatformJobScope Instance { get; } = new();

    /// <summary>
    /// Initializes the shared <see cref="PlatformJobScope"/>, the only instance.
    /// </summary>
    private PlatformJobScope() { }

    /// <inheritdoc />
    public void Dispose() { }
}
