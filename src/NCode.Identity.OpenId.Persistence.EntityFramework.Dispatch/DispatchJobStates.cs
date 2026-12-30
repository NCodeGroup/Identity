// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Dispatch;

/// <summary>
/// Provides the values of a dispatched job's state column.
/// </summary>
// See ADR-1558.
internal static class DispatchJobStates
{
    /// <summary>
    /// The length of the longest value of the state column.
    /// </summary>
    public const int MaxLength = 16;

    /// <summary>
    /// The job awaits delivery.
    /// </summary>
    public const string Pending = "pending";

    /// <summary>
    /// The job was delivered.
    /// </summary>
    public const string Delivered = "delivered";

    /// <summary>
    /// The job is parked and no drainer claims it.
    /// </summary>
    public const string Parked = "parked";
}
