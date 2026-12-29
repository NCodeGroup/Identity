// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.Site.Packages;

public class PackageFamiliesTests
{
    private static string[] GetProjectNames()
    {
        var root = RepositoryRoot.Find();
        var source = Path.Combine(root, "src");
        List<string> names = [];
        foreach (var folder in Directory.GetDirectories(source))
        {
            var name = Path.GetFileName(folder);
            var project = Path.Combine(folder, name + ".csproj");
            if (File.Exists(project))
                names.Add(name);
        }

        names.Sort(StringComparer.Ordinal);
        return [.. names];
    }

    #region All Tests

    [Fact]
    public void All_WhenComparedWithSrc_NameEveryProjectOnce()
    {
        var projects = GetProjectNames();

        string[] packages =
        [
            .. PackageFamilies
                .All.SelectMany(x => x.Packages)
                .Order(StringComparer.Ordinal),
        ];

        Assert.Equal(projects, packages);
    }

    [Fact]
    public void All_WhenRead_HaveDistinctSlugs()
    {
        var slugs = PackageFamilies.All.Select(x => x.Slug).ToArray();

        var distinct = slugs.Distinct(StringComparer.Ordinal).Count();
        Assert.Equal(slugs.Length, distinct);
    }

    #endregion

    #region FamilyOf Tests

    [Fact]
    public void FamilyOf_WhenGivenAPackage_ReturnsItsFamily()
    {
        var family = PackageFamilies.FamilyOf("NCode.Identity.Json");

        Assert.Equal("foundation", family.Slug);
        Assert.Equal("/packages/foundation/", family.PagePath);
    }

    [Fact]
    public void FamilyOf_WhenGivenAnUnknownPackage_Throws()
    {
        Assert.Throws<InvalidOperationException>(() =>
            PackageFamilies.FamilyOf("Unknown")
        );
    }

    #endregion
}
