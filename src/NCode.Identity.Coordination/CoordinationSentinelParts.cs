// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.Coordination;

/// <summary>
/// The Sentinels that name the <c>resp</c> provider's primary, which the <c>CoordinationConnection:Sentinel</c> section
/// binds to. The connection asks them for the primary of a service and follows it through a failover.
/// </summary>
// See ADR-1510.
internal sealed class CoordinationSentinelParts
{
    /// <summary>
    /// Gets the addresses of the Sentinels, each a host name or an IP address with an optional port, such as
    /// <c>sentinel-0.example.com:26379</c>. An IPv6 address that a port follows is written in brackets.
    /// </summary>
    public List<string> Addresses { get; } = [];

    /// <summary>
    /// Gets or sets the name of the service that the Sentinels monitor, which names the primary to connect to.
    /// </summary>
    public string? ServiceName { get; set; }

    /// <summary>
    /// Gets or sets the user name the Sentinels authenticate, which is never the server's own.
    /// </summary>
    public string? Username { get; set; }

    /// <summary>
    /// Gets or sets the password the Sentinels authenticate, which is never the server's own.
    /// </summary>
    public string? Password { get; set; }
}
