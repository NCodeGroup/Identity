// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.AspNetCore.Authorization;
using NCode.Identity.AspNetCore;

namespace NCode.Identity.Bff;

/// <summary>
/// Marks a local BFF API, so the anti-forgery header, Fetch Metadata and a BFF session are required, and a challenge
/// answers <c>401</c>. As endpoint metadata it names the <see cref="BffRateLimits.Surface"/> rate-limit surface, whose
/// limits count the API's requests.
/// </summary>
// See ADR-1246.
[PublicAPI]
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class BffApiAttribute : AuthorizeAttribute, IRateLimitingMetadata
{
    /// <summary>
    /// Initializes a new instance of the <see cref="BffApiAttribute"/> class.
    /// </summary>
    public BffApiAttribute()
    {
        AuthenticationSchemes = BffDefaults.AuthenticationScheme;
    }

    /// <inheritdoc />
    string? IRateLimitingMetadata.Surface => BffRateLimits.Surface;
}
