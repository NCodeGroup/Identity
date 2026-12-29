// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using Xunit;

namespace NCode.Identity.AspNetCore.Tests;

public class FetchMetadataRequestExtensionsTests : BaseTests
{
    private static HttpRequest CreateRequest(string? fetchMode)
    {
        var httpContext = new DefaultHttpContext();
        if (fetchMode is not null)
            httpContext.Request.Headers["Sec-Fetch-Mode"] = fetchMode;
        return httpContext.Request;
    }

    #region IsNavigation Tests

    [Theory]
    [InlineData("navigate")]
    [InlineData("NAVIGATE")]
    public void IsNavigation_WhenTheFetchModeIsNavigate_ReturnsTrue(string fetchMode)
    {
        var request = CreateRequest(fetchMode);

        var result = request.IsNavigation();

        Assert.True(result);
    }

    [Theory]
    [InlineData("cors")]
    [InlineData("no-cors")]
    [InlineData("same-origin")]
    public void IsNavigation_WhenTheFetchModeIsAnotherMode_ReturnsFalse(string fetchMode)
    {
        var request = CreateRequest(fetchMode);

        var result = request.IsNavigation();

        Assert.False(result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void IsNavigation_WithoutTheFetchModeHeader_ReturnsNull(string? fetchMode)
    {
        var request = CreateRequest(fetchMode);

        var result = request.IsNavigation();

        Assert.Null(result);
    }

    [Fact]
    public void IsNavigation_WithNullRequest_Throws()
    {
        HttpRequest request = null!;

        Assert.Throws<ArgumentNullException>(() => request.IsNavigation());
    }

    #endregion
}
