// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Tenants.Keys;

/// <summary>
/// Contains constants for the known values of <see cref="TenantKeyRotationResult.Status"/>: the outcomes of a rotation
/// of a tenant's key. The names are compared ordinally, and a caller refuses a name it does not know, because a
/// replacement of <see cref="ITenantKeyRotator"/> may need an outcome of its own. The management route answers such a
/// name with <c>500</c>, failing closed because it cannot tell what the rotation changed, so a replacement's own
/// outcome reaches the replacement's own callers, and a replacement that needs the route to answer it replaces the
/// route as well.
/// </summary>
// See ADR-1556.
[PublicAPI]
[ExcludeFromCodeCoverage]
public static class TenantKeyRotationStatuses
{
    /// <summary>
    /// The key was rotated and its successor generated.
    /// </summary>
    public const string Rotated = "rotated";

    /// <summary>
    /// The tenant or the key does not exist.
    /// </summary>
    public const string NotFound = "not_found";

    /// <summary>
    /// The cell does not hold the tenant's keys, so it may not change them.
    /// </summary>
    public const string Fenced = "fenced";

    /// <summary>
    /// The server cannot generate a successor of the key, or the key has retired.
    /// </summary>
    public const string NotRotatable = "not_rotatable";

    /// <summary>
    /// The hand-over is in the past, or the successor does not retire after it takes over.
    /// </summary>
    public const string InvalidInstants = "invalid_instants";

    /// <summary>
    /// The key changed since the caller read it.
    /// </summary>
    public const string Conflict = "conflict";
}
