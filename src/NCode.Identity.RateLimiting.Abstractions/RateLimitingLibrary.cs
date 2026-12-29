// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Registration;

namespace NCode.Identity.RateLimiting;

/// <summary>
/// The marker of the rate-limiting library's builder.
/// </summary>
// See ADR-1246.
[PublicAPI]
public readonly struct RateLimitingLibrary : IRegistrationMarker<RateLimitingLibrary>;
