// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Identity.AspNetCore;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// The <see cref="IEndpointGate"/> that judges the <see cref="RateLimitStages.Request"/> stage of the surface an
/// endpoint names, before minimal APIs bind the endpoint's parameters, and answers a request it refuses
/// <c>429 Too Many Requests</c>. <c>WithRateLimiting(surface)</c> adds it to an endpoint or a group, and the
/// rate-limiting library registers its implementation, so a package that holds only these contracts limits its own
/// endpoints.
/// </summary>
// See ADR-1246.
[PublicAPI]
public interface IRateLimitGate : IEndpointGate;
