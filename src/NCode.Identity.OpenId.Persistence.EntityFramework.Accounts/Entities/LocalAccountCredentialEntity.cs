// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NCode.Identity.OpenId.Accounts;
using NCode.Identity.OpenId.Persistence.EntityFramework.Configuration;
using NCode.Identity.OpenId.Persistence.EntityFramework.Core.Entities;
using NCode.Identity.OpenId.Persistence.EntityFramework.Entities;
using NCode.Identity.Persistence;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Accounts.Entities;

/// <summary>
/// Entity framework data contract for a credential, such as a second factor, owned by a
/// <see cref="LocalAccountEntity"/>. The complimentary DTO is <c>PersistedLocalAccountCredential</c>. The kind's own
/// data is never a secret; the secret, if any, is held protected in <see cref="ProtectedSecret"/>. The unique index on
/// the external identifier is filtered in the model contributor, so a credential without one takes no part in it.
/// </summary>
[Index(nameof(NormalizedTenantId), nameof(NormalizedCredentialId), IsUnique = true)]
[Index(nameof(NormalizedTenantId), nameof(LocalAccountId))]
[Index(nameof(NormalizedTenantId), nameof(Kind), nameof(ExternalId), IsUnique = true)]
internal sealed class LocalAccountCredentialEntity : ISupportTenantEntity, ISupportConcurrencyToken
{
    [Key]
    [SurrogateKey]
    public required Guid Id { get; init; }

    [ForeignKey(nameof(Tenant))]
    public required Guid TenantId { get; init; }

    [Unicode(false)]
    [MaxLength(MaxLengths.ResourceId)]
    public required string NormalizedTenantId { get; init; }

    [ForeignKey(nameof(Account))]
    public required Guid LocalAccountId { get; init; }

    [Unicode(false)]
    [MaxLength(MaxLengths.ResourceId)]
    public required string CredentialId { get; init; }

    [Unicode(false)]
    [MaxLength(MaxLengths.ResourceId)]
    public required string NormalizedCredentialId { get; init; }

    [MaxLength(AccountMaxLengths.CredentialKind)]
    public required string Kind { get; init; }

    [MaxLength(AccountMaxLengths.CredentialName)]
    public required string Name { get; set; }

    [MaxLength(AccountMaxLengths.CredentialExternalId)]
    public string? ExternalId { get; init; }

    public required DateTimeOffset CreatedWhen { get; init; }

    public DateTimeOffset? LastUsedWhen { get; set; }

    public int FailureCount { get; set; }

    /// <summary>
    /// Gets or sets the kind's own data as JSON, converted to a string column by the shared JsonElement value
    /// converter.
    /// </summary>
    public required JsonElement DataJson { get; set; }

    /// <summary>
    /// Gets or sets the envelope that protects the secret under the tenant's master key, or <see langword="null"/> when
    /// the credential has no secret.
    /// </summary>
    [Unicode(false)]
    [MaxLength(4000)]
    public string? ProtectedSecret { get; set; }

    [Unicode(false)]
    [MaxLength(MaxLengths.ConcurrencyToken)]
    [ConcurrencyCheck]
    public required string ConcurrencyToken { get; set; }

    public required TenantEntity Tenant { get; init; }

    public required LocalAccountEntity Account { get; init; }
}
