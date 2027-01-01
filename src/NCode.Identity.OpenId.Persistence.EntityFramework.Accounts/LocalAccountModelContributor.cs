// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.EntityFrameworkCore;
using NCode.Identity.OpenId.Persistence.EntityFramework.Accounts.Entities;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Accounts;

/// <summary>
/// Contributes the local account entities to the shared <see cref="OpenIdDbContext"/> model so a local account and its
/// federated identity in the account's connection can be written in the same unit of work.
/// </summary>
internal sealed class LocalAccountModelContributor : IOpenIdModelContributor
{
    /// <inheritdoc />
    public void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<LocalAccountEntity>(entity =>
        {
            entity.ToTable("LocalAccounts");

            // One-to-many account → profile claims, keyed by a shadow foreign key.
            entity.HasMany(account => account.Claims).WithOne();
        });

        modelBuilder.Entity<LocalAccountClaimEntity>().ToTable("LocalAccountClaims");

        // Every foreign key stays Restrict, so the store removes an account's credentials with the account.
        // See ADR-1212.
        modelBuilder
            .Entity<LocalAccountEntity>()
            .HasMany<LocalAccountCredentialEntity>()
            .WithOne(credential => credential.Account);

        modelBuilder.Entity<LocalAccountCredentialEntity>(entity =>
        {
            entity.ToTable("LocalAccountCredentials");

            // A credential without an external identifier takes no part in the kind's uniqueness.
            entity
                .HasIndex(credential => new
                {
                    credential.NormalizedTenantId,
                    credential.Kind,
                    credential.ExternalId,
                })
                .IsUnique()
                .HasFilter("\"ExternalId\" IS NOT NULL");
        });
    }
}
