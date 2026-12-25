// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Coordination;

namespace NCode.Identity.Bff.Tokens;

/// <summary>
/// A won refresh lease: its grant, the key of its fence and how long it lasts.
/// </summary>
/// <param name="Grant">The lease grant, which carries the owner token and the fencing token.</param>
/// <param name="FenceKey">The key of the fence record that admits the lease's holders in fencing-token order.</param>
/// <param name="TimeToLive">How long the lease lasts from its acquisition or renewal.</param>
internal sealed record BffRefreshHold(
    LeaseGrant Grant,
    CoordinationKey FenceKey,
    TimeToLive TimeToLive
);
