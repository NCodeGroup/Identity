// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Connections;

/// <summary>
/// Maps the claims an upstream provider asserted through the claim mapping of its connection, and judges whether the
/// mapped email address counts as verified. The result depends on the identity alone.
/// </summary>
// See ADR-1564.
[PublicAPI]
public interface IConnectionClaimMapper
{
    /// <summary>
    /// Maps the claims of an upstream identity. An upstream claim the mapping does not list is dropped.
    /// </summary>
    /// <param name="upstreamIdentity">What the provider asserted, with the mapping of its connection.</param>
    /// <returns>The mapped claims and whether the mapped email address counts as verified.</returns>
    MappedUpstreamClaims Map(UpstreamIdentity upstreamIdentity);
}
