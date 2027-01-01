// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using NCode.Identity.OpenId.Persistence.DataContracts;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Core.Stores;

/// <summary>
/// Contains the summary projection of a connection with the surrogate key that a page of summaries continues from. The
/// key stays inside the store.
/// </summary>
// See ADR-1517.
[ExcludeFromCodeCoverage]
internal sealed class ConnectionSummaryRow
{
    /// <summary>
    /// Gets the surrogate key of the connection.
    /// </summary>
    public required Guid Id { get; init; }

    /// <summary>
    /// Gets the summary projection of the connection.
    /// </summary>
    public required ConnectionSummaryProjection Projection { get; init; }
}
