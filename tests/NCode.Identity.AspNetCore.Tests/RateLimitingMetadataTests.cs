// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Xunit;

namespace NCode.Identity.AspNetCore.Tests;

public sealed class RateLimitingMetadataTests : BaseTests
{
    #region ForSurface Tests

    [Fact]
    public void ForSurface_WithAName_NamesTheSurface()
    {
        var metadata = RateLimitingMetadata.ForSurface("surface");

        Assert.Equal("surface", metadata.Surface);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void ForSurface_WhenTheNameIsBlank_Throws(string surface)
    {
        Assert.Throws<ArgumentException>(() => RateLimitingMetadata.ForSurface(surface));
    }

    #endregion

    #region Disabled Tests

    [Fact]
    public void Disabled_Always_NamesNoSurface()
    {
        Assert.Null(RateLimitingMetadata.Disabled.Surface);
    }

    #endregion
}
