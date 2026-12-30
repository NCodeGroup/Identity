// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.Dispatch;

/// <summary>
/// Provides the names of the scopes that bound the concurrent deliveries of dispatch jobs, the known values of
/// <see cref="DispatchPermitRequest.Scope"/>.
/// </summary>
// See ADR-1558.
[PublicAPI]
public static class DispatchPermitScopes
{
    /// <summary>
    /// The scope that bounds the jobs of one kind that share one concurrency key, at the limit the kind declares.
    /// </summary>
    public const string ConcurrencyKey = "concurrency-key";

    /// <summary>
    /// The scope that bounds the jobs of one tenant.
    /// </summary>
    public const string Tenant = "tenant";
}
