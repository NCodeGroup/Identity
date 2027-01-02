// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Connections.OpenIdConnect.Logging;

/// <summary>
/// Defines the reserved logging event IDs for the <c>NCode.Identity.OpenId.Connections.OpenIdConnect</c> package.
/// </summary>
/// <remarks>
/// This package reserves the <c>42000</c>–<c>42999</c> band per the logging conventions. Values are append-only: never
/// renumber or reuse a shipped identifier.
/// </remarks>
internal static class EventIds
{
    /// <summary>
    /// The first identifier of the package's band.
    /// </summary>
    private const int Base = 42000;

    /// <summary>
    /// Identifies the warning that a connection's provider could not be reached or answered a document it refuses.
    /// </summary>
    public const int ProviderUnreachable = Base + 1;
}
