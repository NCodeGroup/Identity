// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.Persistence;
using Xunit;

namespace NCode.Identity.OpenId.Host.Database.Tests;

public sealed class HostMigrationExpandOnlyTests
{
    public static TheoryData<string> HostMigrations => HostMigrationCatalog.GetNames();

    [Theory]
    [MemberData(nameof(HostMigrations))]
    public void HostMigration_WhenChecked_KeepsThePreviousReleaseWorking(string migrationName)
    {
        var migration = HostMigrationCatalog.Create(migrationName);

        var violations = ExpandOnlyRule.Check(migration);

        Assert.True(
            violations.Count == 0,
            $"{migrationName}: {string.Join(" ", violations)} See ADR-1180."
        );
    }
}
