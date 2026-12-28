// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Tenants.Keys;

/// <summary>
/// The outcomes of a rotation of a tenant's key. The set is closed: it is the operation's own contract.
/// </summary>
// See ADR-1556.
[PublicAPI]
public enum TenantKeyRotationStatus
{
    /// <summary>
    /// The key was rotated and its successor generated.
    /// </summary>
    Rotated,

    /// <summary>
    /// The tenant or the key does not exist.
    /// </summary>
    NotFound,

    /// <summary>
    /// The cell does not hold the tenant's keys, so it may not change them.
    /// </summary>
    Fenced,

    /// <summary>
    /// The server cannot generate a successor of the key, or the key has retired.
    /// </summary>
    NotRotatable,

    /// <summary>
    /// The hand-over is in the past, or the successor does not retire after it takes over.
    /// </summary>
    InvalidInstants,

    /// <summary>
    /// The key changed since the caller read it, or another change won the race.
    /// </summary>
    Conflict,
}
