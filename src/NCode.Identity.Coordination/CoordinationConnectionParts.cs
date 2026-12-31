// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.Coordination;

/// <summary>
/// The parts of a networked coordination provider's connection that the <c>CoordinationConnection</c> section binds to.
/// The section binds strictly, so a key that is not one of these properties stops the host.
/// </summary>
// See ADR-1510.
internal sealed class CoordinationConnectionParts
{
    /// <summary>
    /// Gets or sets the host name or address of the server. The <c>resp</c> provider refuses it beside
    /// <see cref="Sentinel"/>, whose Sentinels name the server.
    /// </summary>
    public string? Host { get; set; }

    /// <summary>
    /// Gets or sets the TCP port of the server, a number from 1 to 65535.
    /// </summary>
    public string? Port { get; set; }

    /// <summary>
    /// Gets or sets the name of the database, which the <c>postgresql</c> provider needs and the <c>resp</c> provider
    /// refuses.
    /// </summary>
    public string? Name { get; set; }

    /// <summary>
    /// Gets or sets the user name.
    /// </summary>
    public string? Username { get; set; }

    /// <summary>
    /// Gets or sets the password.
    /// </summary>
    public string? Password { get; set; }

    /// <summary>
    /// Gets or sets the path of a PEM file that holds one or more certificate authorities, such as the authority of an
    /// operator's cluster. When it is set, the server's certificate, and that of each Sentinel, must chain to one of
    /// them, and the authorities the pod trusts otherwise are not consulted.
    /// </summary>
    public string? CaCertificatesPath { get; set; }

    /// <summary>
    /// Gets the Sentinels that name the server, which the <c>resp</c> provider takes in place of <see cref="Host"/> and
    /// <see cref="Port"/> and the <c>postgresql</c> provider refuses.
    /// </summary>
    public CoordinationSentinelParts Sentinel { get; } = new();
}
