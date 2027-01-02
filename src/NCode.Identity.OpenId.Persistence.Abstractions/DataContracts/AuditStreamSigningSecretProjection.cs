// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;
using NCode.Identity.Persistence;

namespace NCode.Identity.OpenId.Persistence.DataContracts;

/// <summary>
/// Contains a read projection of an audit stream's signing secret for a reader that shows the secret's metadata. It has
/// no member for the secret's protected value, so its query reads none.
/// </summary>
// See ADR-1080 and ADR-1534.
[PublicAPI]
[ExcludeFromCodeCoverage]
public sealed class AuditStreamSigningSecretProjection
{
    /// <summary>
    /// Gets the identifier of the secret, unique within its stream.
    /// </summary>
    [MaxLength(MaxLengths.ResourceId)]
    public required string SecretId { get; init; }

    /// <summary>
    /// Gets the time at which the secret was created.
    /// </summary>
    public required DateTimeOffset CreatedTime { get; init; }

    /// <summary>
    /// Gets the time after which the stream no longer signs with the secret, or <see langword="null"/> while the secret
    /// is the stream's current one.
    /// </summary>
    public required DateTimeOffset? ExpiryTime { get; init; }
}
