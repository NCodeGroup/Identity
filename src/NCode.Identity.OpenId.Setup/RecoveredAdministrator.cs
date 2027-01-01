// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.OpenId.Management;

namespace NCode.Identity.OpenId.Setup;

/// <summary>
/// Represents the outcome of staging the administrator account of a recovery.
/// </summary>
internal sealed record RecoveredAdministrator
{
    /// <summary>
    /// Gets the identifier of the administrator's principal.
    /// </summary>
    public string PrincipalId { get; init; } = string.Empty;

    /// <summary>
    /// Gets the identifier of the administrator's local account.
    /// </summary>
    public string LocalAccountId { get; init; } = string.Empty;

    /// <summary>
    /// Gets a value indicating whether the recovery created the account.
    /// </summary>
    public bool Created { get; init; }

    /// <summary>
    /// Gets the identifier of the administrator role assignment, when the recovery made one.
    /// </summary>
    public string? AssignmentId { get; init; }

    /// <summary>
    /// Gets the second factors that the recovery removed.
    /// </summary>
    public IReadOnlyList<RemovedSecondFactor> RemovedSecondFactors { get; init; } = [];

    /// <summary>
    /// Gets the failure that stopped the recovery, or <see langword="null"/> when it succeeded.
    /// </summary>
    public ManagementError? Error { get; init; }
}
