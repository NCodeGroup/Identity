// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using JetBrains.Annotations;
using NCode.Identity.Persistence;

namespace NCode.Identity.OpenId.Accounts.Stores;

/// <summary>
/// Contains one local-account credential as an <see cref="ILocalAccountTransferStore"/> reads and writes it as a
/// whole: the credential and its secret exactly as the store holds it. It carries the protected secret, so it is
/// sensitive and is handled only inside an encrypted transfer.
/// </summary>
[PublicAPI]
[ExcludeFromCodeCoverage]
public sealed class LocalAccountCredentialTransferRecord
{
    /// <summary>
    /// Gets the identifier of the local account that holds the credential.
    /// </summary>
    [MaxLength(MaxLengths.ResourceId)]
    public required string LocalAccountId { get; init; }

    /// <summary>
    /// Gets the opaque identifier of the credential, which an import keeps.
    /// </summary>
    [MaxLength(MaxLengths.ResourceId)]
    public required string CredentialId { get; init; }

    /// <summary>
    /// Gets the kind of the credential.
    /// </summary>
    [MaxLength(AccountMaxLengths.CredentialKind)]
    public required string Kind { get; init; }

    /// <summary>
    /// Gets the name of the credential as people read it.
    /// </summary>
    [MaxLength(AccountMaxLengths.CredentialName)]
    public required string Name { get; init; }

    /// <summary>
    /// Gets the identifier that the kind assigns to the credential, or <c>null</c> when the kind assigns none.
    /// </summary>
    [MaxLength(AccountMaxLengths.CredentialExternalId)]
    public string? ExternalId { get; init; }

    /// <summary>
    /// Gets the moment the credential was created.
    /// </summary>
    public required DateTimeOffset CreatedWhen { get; init; }

    /// <summary>
    /// Gets the moment the credential was last used, or <c>null</c> when it never was.
    /// </summary>
    public DateTimeOffset? LastUsedWhen { get; init; }

    /// <summary>
    /// Gets the number of consecutive failed uses of the credential.
    /// </summary>
    public int FailureCount { get; init; }

    /// <summary>
    /// Gets the kind's own data of the credential, which is never a secret.
    /// </summary>
    public required JsonElement Data { get; init; }

    /// <summary>
    /// Gets the concurrency token of the credential.
    /// </summary>
    [MaxLength(MaxLengths.ConcurrencyToken)]
    public required string ConcurrencyToken { get; init; }

    /// <summary>
    /// Gets the protected secret as the exporting store holds it, the envelope exactly as stored, or <c>null</c> when
    /// the credential has none.
    /// </summary>
    public string? ProtectedSecret { get; init; }
}
