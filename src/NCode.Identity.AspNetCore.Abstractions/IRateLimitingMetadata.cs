// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.AspNetCore;

/// <summary>
/// Represents endpoint metadata that names the rate-limit surface whose limits count an endpoint's requests, or opts
/// the endpoint out of rate limiting. The last instance in an endpoint's metadata wins, so an endpoint or a child group
/// overrides what its group names. An attribute that implements it names the surface of every action, page, hub or
/// route handler it marks.
/// </summary>
// See ADR-1246.
[PublicAPI]
public interface IRateLimitingMetadata
{
    /// <summary>
    /// Gets the name of the surface whose limits count the endpoint's requests, or <see langword="null"/> when the
    /// endpoint is not limited.
    /// </summary>
    string? Surface { get; }
}
