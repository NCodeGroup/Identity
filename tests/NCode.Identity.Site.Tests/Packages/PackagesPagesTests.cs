// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Buffers;

namespace NCode.Identity.Site.Packages;

/// <summary>
/// Each family's page in the Packages section names every package of the family, so every project folder under
/// <c>src/</c> is named on a page of the section.
/// </summary>
public class PackagesPagesTests
{
    public static TheoryData<string> Slugs { get; } =
    [.. PackageFamilies.All.Select(x => x.Slug)];

    #region Page Tests

    [Theory]
    [MemberData(nameof(Slugs))]
    public void Page_WhenRead_NamesEveryPackageOfItsFamily(string slug)
    {
        var family = PackageFamilies.All.Single(x => x.Slug == slug);
        var path = Path.Combine(
            RepositoryRoot.Find(),
            "docs",
            "site",
            "packages",
            slug + ".mdx"
        );
        Assert.True(File.Exists(path), $"{path} does not exist.");
        var page = File.ReadAllText(path, SecureEncoding.UTF8);

        foreach (var package in family.Packages)
            Assert.Contains($"`{package}`", page, StringComparison.Ordinal);
    }

    #endregion
}
