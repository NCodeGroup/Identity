// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.Persistence;
using Xunit;

namespace NCode.Identity.OpenId.Host.Database.Tests;

public sealed class HostMigrationExpandOnlyTests
{
    public static TheoryData<string> HostMigrations => HostMigrationCatalog.GetNames();

    #region Expand-Only Tests

    [Theory]
    [MemberData(nameof(HostMigrations))]
    public void HostMigration_WhenChecked_KeepsThePreviousReleaseWorking(string migrationName)
    {
        var migration = HostMigrationCatalog.Create(migrationName);

        var violations = ExpandOnlyRule.Check(migration);
        var violationText = string.Join(" ", violations);

        Assert.True(violations.Count == 0, $"{migrationName}: {violationText} See ADR-1180.");
    }

    #endregion
}
