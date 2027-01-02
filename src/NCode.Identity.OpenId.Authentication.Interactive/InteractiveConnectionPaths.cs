// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// Derives the paths of a redirect connection from the route constants the interactive surface maps.
/// </summary>
// See ADR-1562.
internal static class InteractiveConnectionPaths
{
    private const string NamePlaceholder = "{name}";

    private static string BasePrefix { get; } = InteractiveAuthenticationDefaults.BasePath + "/";

    /// <summary>
    /// Gets the path of a connection's callback, from the root of the tenant's host.
    /// </summary>
    /// <param name="name">The name of the connection.</param>
    /// <returns>The path, with the name escaped.</returns>
    public static string GetCallbackPath(string name)
    {
        var escapedName = Uri.EscapeDataString(name);
        return InteractiveAuthenticationDefaults.ConnectionCallbackPath.Replace(
            NamePlaceholder,
            escapedName,
            StringComparison.Ordinal
        );
    }

    /// <summary>
    /// Gets the path of a connection's start, relative to the surface's base, which already ends in
    /// <c>/account/</c>.
    /// </summary>
    /// <param name="name">The name of the connection.</param>
    /// <returns>The path without the base path, with the name escaped.</returns>
    public static string GetStartPathFromSurface(string name)
    {
        var escapedName = Uri.EscapeDataString(name);
        var startPath = InteractiveAuthenticationDefaults.ConnectionStartPath[BasePrefix.Length..];
        return startPath.Replace(NamePlaceholder, escapedName, StringComparison.Ordinal);
    }
}
