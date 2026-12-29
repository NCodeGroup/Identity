// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.Site.Packages;

public class PackageFamiliesTests
{
    #region All Tests

    [Fact]
    public void All_WhenComparedWithSrc_NameEveryProjectOnce()
    {
        var projects = SourcePackages.GetNames();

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
    }

    [Fact]
    public void FamilyOf_WhenGivenAPackage_ReturnsAFamilyWhosePagePathNamesItsSlug()
    {
        var family = PackageFamilies.FamilyOf("NCode.Identity.Json");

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
