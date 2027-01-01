// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using JetBrains.Annotations;
using NCode.Identity.OpenId.Persistence;
using NCode.Identity.Persistence;

namespace NCode.Identity.OpenId.Accounts.DataContracts;

/// <summary>
/// Contains the data for a persisted local-account credential: one second factor, such as a mailed code, that an
/// account holds. A protected secret of the credential is never carried on this data contract; it is a store-internal
/// detail that the <see cref="Stores.ILocalAccountCredentialStore"/> reveals on request.
/// </summary>
[PublicAPI]
[ExcludeFromCodeCoverage]
public sealed class PersistedLocalAccountCredential : ISupportTenantId, ISupportConcurrencyToken
{
    /// <summary>
    /// Gets the identifier of the tenant that owns this credential.
    /// </summary>
    [MaxLength(MaxLengths.ResourceId)]
    public required string TenantId { get; init; }

    /// <summary>
    /// Gets the identifier of the local account that holds this credential.
    /// </summary>
    [MaxLength(MaxLengths.ResourceId)]
    public required string LocalAccountId { get; init; }

    /// <summary>
    /// Gets the server-generated opaque identifier of this credential.
    /// </summary>
    [MaxLength(MaxLengths.ResourceId)]
    public required string CredentialId { get; init; }

    /// <summary>
    /// Gets the kind of the credential, which names the second factor that owns it.
    /// </summary>
    [MaxLength(AccountMaxLengths.CredentialKind)]
    public required string Kind { get; init; }

    /// <summary>
    /// Gets the name of the credential as people read it.
    /// </summary>
    [MaxLength(AccountMaxLengths.CredentialName)]
    public required string Name { get; init; }

    /// <summary>
    /// Gets the identifier that the kind assigns to the credential, unique for its kind among the tenant's accounts in
    /// one store, or <c>null</c> when the kind assigns none.
    /// </summary>
    [MaxLength(AccountMaxLengths.CredentialExternalId)]
    public string? ExternalId { get; init; }

    /// <summary>
    /// Gets the moment the credential was created.
    /// </summary>
    public required DateTimeOffset CreatedWhen { get; init; }

    /// <summary>
    /// Gets or sets the moment the credential was last used, or <c>null</c> when it never was.
    /// </summary>
    public DateTimeOffset? LastUsedWhen { get; set; }

    /// <summary>
    /// Gets or sets the number of consecutive failed uses of the credential, which suspends the credential at
    /// <see cref="LocalAccountCredentialLimits.SuspendedFailureCount"/>.
    /// </summary>
    public int FailureCount { get; set; }

    /// <summary>
    /// Gets or sets the kind's own data of the credential, which is never a secret.
    /// </summary>
    public required JsonElement Data { get; set; }

    /// <summary>
    /// Gets a value indicating whether the store holds a protected secret for the credential.
    /// </summary>
    public bool HasSecret { get; init; }

    /// <inheritdoc />
    [MaxLength(MaxLengths.ConcurrencyToken)]
    public required string ConcurrencyToken { get; set; }
}
