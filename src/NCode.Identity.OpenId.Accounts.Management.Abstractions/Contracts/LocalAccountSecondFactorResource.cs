// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Accounts.Management.Contracts;

/// <summary>
/// Represents the REST resource for one second factor of a local account. It carries metadata only, never a secret or a
/// credential's data.
/// </summary>
[PublicAPI]
[ExcludeFromCodeCoverage]
public sealed class LocalAccountSecondFactorResource
{
    /// <summary>
    /// Gets the opaque identifier of the credential.
    /// </summary>
    public required string CredentialId { get; init; }

    /// <summary>
    /// Gets the kind of the second factor.
    /// </summary>
    public required string Kind { get; init; }

    /// <summary>
    /// Gets the display name of the credential.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// Gets the instant the credential was created.
    /// </summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>
    /// Gets the instant the credential was last used, or <see langword="null"/> when it was never used.
    /// </summary>
    public DateTimeOffset? LastUsedAt { get; init; }

    /// <summary>
    /// Gets a value indicating whether the credential is suspended: its count of consecutive failures reached the limit
    /// that suspends a credential.
    /// </summary>
    public required bool IsSuspended { get; init; }
}
