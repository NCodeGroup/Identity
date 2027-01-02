// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Client;

/// <summary>
/// Names the transports that a <see cref="ClientRegistration"/> sends its calls through.
/// </summary>
// See ADR-1563.
[PublicAPI]
public static class OpenIdClientTransports
{
    /// <summary>
    /// The host's own client, for providers that the host's operator configures.
    /// </summary>
    public const string Host = "host";

    /// <summary>
    /// The guarded client of a tenant's connection.
    /// </summary>
    public const string Upstream = "upstream";

    /// <summary>
    /// Determines whether a transport name is one of the known transports.
    /// </summary>
    /// <param name="transport">The transport name to test.</param>
    /// <returns><see langword="true"/> when the name is <see cref="Host"/> or <see cref="Upstream"/>.</returns>
    public static bool IsKnown(string? transport) =>
        string.Equals(transport, Host, StringComparison.Ordinal)
        || string.Equals(transport, Upstream, StringComparison.Ordinal);
}
