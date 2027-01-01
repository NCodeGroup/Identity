// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Contains the server-owned claim types that name a connection or what came through one.
/// </summary>
// See ADR-1535 and ADR-1565.
[PublicAPI]
public static class ConnectionClaimTypes
{
    /// <summary>
    /// The claim type that holds the identifier of the connection a subject signed in through. The server stamps it and
    /// never copies an upstream claim of this type.
    /// </summary>
    public const string Connection = "urn:ncode:identity:connection";

    /// <summary>
    /// The claim type that marks a token as issued from a token an upstream provider issued, or as descended from one
    /// that was. The server never copies an upstream claim of this type.
    /// </summary>
    public const string Presented = "urn:ncode:identity:presented";
}
