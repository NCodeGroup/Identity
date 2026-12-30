// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using NCode.Identity.AspNetCore;

namespace NCode.Identity.Bff;

/// <summary>
/// Marks a SignalR hub of the BFF host, so a BFF session authenticates its negotiate and connection requests when Fetch
/// Metadata shows no cross-site request and the <c>Origin</c>, when sent, is the frontend's public origin or a trusted
/// origin, and a challenge answers <c>401</c>. As endpoint metadata it names the <see cref="BffRateLimits.Surface"/>
/// rate-limit surface, whose limits count the hub's negotiate request and each of its connect requests.
/// </summary>
// See ADR-1246.
[PublicAPI]
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class BffHubAttribute : AuthorizeAttribute, IRateLimitingMetadata
{
    /// <summary>
    /// Initializes a new instance of the <see cref="BffHubAttribute"/> class.
    /// </summary>
    public BffHubAttribute()
    {
        AuthenticationSchemes = BffDefaults.AuthenticationScheme;
    }

    /// <inheritdoc />
    string? IRateLimitingMetadata.Surface => BffRateLimits.Surface;
}
