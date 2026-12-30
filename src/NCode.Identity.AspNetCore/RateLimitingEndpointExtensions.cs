// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.AspNetCore.Http;

namespace NCode.Identity.AspNetCore;

/// <summary>
/// Provides extension members that read the <see cref="IRateLimitingMetadata"/> of an <see cref="Endpoint"/>.
/// </summary>
// See ADR-1246.
[PublicAPI]
public static class RateLimitingEndpointExtensions
{
    /// <param name="endpoint">The <see cref="Endpoint"/> instance, or <see langword="null"/> when none is
    /// selected.</param>
    extension(Endpoint? endpoint)
    {
        /// <summary>
        /// Gets the last <see cref="IRateLimitingMetadata"/> of the endpoint, which names the surface whose limits
        /// count its requests or opts it out, or <see langword="null"/> when the endpoint names neither.
        /// </summary>
        public IRateLimitingMetadata? RateLimiting =>
            endpoint?.Metadata.GetMetadata<IRateLimitingMetadata>();
    }
}
