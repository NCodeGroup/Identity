// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.Site;

public class SourcePackagesTests
{
    #region GetNames Tests

    [Fact]
    public void GetNames_WhenRead_ReturnsThemInOrdinalOrder()
    {
        var names = SourcePackages.GetNames();

        string[] ordered = [.. names.Order(StringComparer.Ordinal)];
        Assert.Equal(ordered, names);
    }

    [Fact]
    public void GetNames_WhenRead_ReturnsFoldersThatEachHoldTheirProject()
    {
        var root = RepositoryRoot.Find();
        var source = Path.Combine(root, "src");

        var names = SourcePackages.GetNames();

        Assert.NotEmpty(names);
        foreach (var name in names)
        {
            var project = Path.Combine(source, name, name + ".csproj");
            var exists = File.Exists(project);
            Assert.True(exists, $"{project} does not exist.");
        }
    }

    #endregion
}
