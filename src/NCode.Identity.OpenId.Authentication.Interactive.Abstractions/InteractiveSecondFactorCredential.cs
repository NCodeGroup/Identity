// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// Describes a second-factor credential that the signed-in end user holds, as the security page lists it. It carries no
/// secret.
/// </summary>
// See ADR-1566.
[PublicAPI]
[ExcludeFromCodeCoverage]
public sealed class InteractiveSecondFactorCredential
{
    /// <summary>
    /// The greatest length of the name of a credential.
    /// </summary>
    public const int MaxNameLength = 64;

    /// <summary>
    /// Gets the identifier of the credential.
    /// </summary>
    public required string CredentialId { get; init; }

    /// <summary>
    /// Gets the kind of the credential, such as one of the <see cref="SecondFactorKinds"/>.
    /// </summary>
    public required string Kind { get; init; }

    /// <summary>
    /// Gets the name the end user gave the credential.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// Gets the moment the credential was enrolled.
    /// </summary>
    public required DateTimeOffset CreatedWhen { get; init; }

    /// <summary>
    /// Gets the moment the credential was last used, or <see langword="null"/> when it never was.
    /// </summary>
    public DateTimeOffset? LastUsedWhen { get; init; }

    /// <summary>
    /// Gets a value indicating whether too many wrong responses suspended the credential, which judges no response
    /// until it is removed.
    /// </summary>
    public bool IsSuspended { get; init; }

    /// <summary>
    /// Gets a value indicating whether the credential is a passkey registered for another address of the tenant.
    /// </summary>
    public bool IsRegisteredElsewhere { get; init; }

    /// <summary>
    /// Gets the number of codes a set of recovery codes has left, or <see langword="null"/> for another kind.
    /// </summary>
    public int? RemainingCodes { get; init; }
}
