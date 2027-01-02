// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Accounts.Authentication;

/// <summary>
/// Represents what a stored credential's data shows to the security page, beyond its metadata.
/// </summary>
// See ADR-1566.
public sealed record LocalAccountCredentialState
{
    /// <summary>
    /// Gets the state of a credential whose data shows nothing beyond its metadata.
    /// </summary>
    public static LocalAccountCredentialState None { get; } = new();

    /// <summary>
    /// Gets a value indicating whether the credential is a passkey registered for another address of the tenant.
    /// </summary>
    public bool IsRegisteredElsewhere { get; init; }

    /// <summary>
    /// Gets the number of codes a set of recovery codes has left, or <see langword="null"/> for another kind.
    /// </summary>
    public int? RemainingCodes { get; init; }
}
