// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.Site;

public class RepositoryRootTests
{
    #region Find Tests

    [Fact]
    public void Find_WhenRunFromTheOutputFolder_ReturnsTheFolderThatHoldsTheSite()
    {
        var root = RepositoryRoot.Find();

        var siteConfiguration = Path.Combine(root, "docs", "site", "site.config.json");
        var exists = File.Exists(siteConfiguration);
        Assert.True(exists);
    }

    [Fact]
    public void Find_WhenNoFolderHoldsTheSolution_Throws()
    {
        var start = Directory.CreateTempSubdirectory();
        try
        {
            Assert.Throws<InvalidOperationException>(() =>
                RepositoryRoot.Find(start.FullName)
            );
        }
        finally
        {
            start.Delete(recursive: true);
        }
    }

    #endregion
}
