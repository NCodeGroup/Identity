// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Xunit;

namespace NCode.Identity.OpenId.Authentication.Interactive.Tests;

public class InteractiveConnectionPathsTests
{
    #region GetCallbackPath Tests

    [Fact]
    public void GetCallbackPath_WhenTheNameNeedsEscaping_EscapesIt()
    {
        var path = InteractiveConnectionPaths.GetCallbackPath("a b");

        Assert.Equal("/account/connections/a%20b/callback", path);
    }

    #endregion

    #region GetStartPathFromSurface Tests

    [Fact]
    public void GetStartPathFromSurface_WhenCalled_ReturnsTheStartPathWithoutTheBasePath()
    {
        var path = InteractiveConnectionPaths.GetStartPathFromSurface("corp");

        Assert.Equal("connections/corp/start", path);
    }

    #endregion
}
