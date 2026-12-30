// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.EntityFrameworkCore;
using NCode.Identity.OpenId.Persistence.EntityFramework.Dispatch.Entities;

namespace NCode.Identity.OpenId.Persistence.EntityFramework.Dispatch;

/// <summary>
/// Contributes the dispatched job entity to the shared <see cref="OpenIdDbContext"/> model so a job is written in the
/// unit of work of the change it follows.
/// </summary>
// See ADR-1558.
internal sealed class DispatchModelContributor : IOpenIdModelContributor
{
    /// <inheritdoc />
    public void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<DispatchJobEntity>(entity =>
        {
            entity.ToTable("DispatchJobs");
            entity.Property(job => job.Id).ValueGeneratedNever();
        });
    }
}
