// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using NCode.Identity.Bff.RateLimiting;
using NCode.Identity.RateLimiting;
using Xunit;

namespace NCode.Identity.Bff.Tests.RateLimiting;

public sealed class BffRateLimitSurfaceTests : BaseTests
{
    #region Scaffolding

    private BffRateLimitSurface CreateSurface(RateLimitScope scope)
    {
        var mockHostScopes = CreateStrictMock<IHostRateLimitScopeProvider>();
        mockHostScopes.Setup(x => x.GetScope(BffRateLimits.Surface)).Returns(scope).Verifiable();
        return new BffRateLimitSurface(mockHostScopes.Object);
    }

    private static DefaultHttpContext CreateContext(string? fetchMode)
    {
        var httpContext = new DefaultHttpContext();
        if (fetchMode is not null)
            httpContext.Request.Headers["Sec-Fetch-Mode"] = fetchMode;

        return httpContext;
    }

    #endregion

    #region Name Tests

    [Fact]
    public void Name_Always_IsTheBffSurface()
    {
        var surface = CreateSurface(CreateStrictMock<RateLimitScope>().Object);

        Assert.Equal("bff", surface.Name);
    }

    #endregion

    #region GetScopeAsync Tests

    [Fact]
    public async Task GetScopeAsync_Always_ReturnsTheHostScopeOfTheBffSurface()
    {
        var expected = CreateStrictMock<RateLimitScope>().Object;
        var surface = CreateSurface(expected);

        var scope = await surface.GetScopeAsync(new DefaultHttpContext(), CancellationToken.None);

        Assert.Same(expected, scope);
    }

    #endregion

    #region GetRefusalBody Tests

    [Fact]
    public void GetRefusalBody_WhenTheRequestIsANavigation_ReturnsThePage()
    {
        var surface = CreateSurface(CreateStrictMock<RateLimitScope>().Object);

        var body = surface.GetRefusalBody(CreateContext("navigate"), TimeSpan.FromSeconds(5));

        var page = Assert.IsType<BffRateLimitPage>(body);
        Assert.Equal(TimeSpan.FromSeconds(5), page.RetryAfter);
    }

    [Fact]
    public void GetRefusalBody_WhenTheRequestIsAnApiCall_ReturnsNoBodyOfItsOwn()
    {
        var surface = CreateSurface(CreateStrictMock<RateLimitScope>().Object);

        var body = surface.GetRefusalBody(CreateContext("cors"), TimeSpan.FromSeconds(5));

        Assert.Null(body);
    }

    [Fact]
    public void GetRefusalBody_WhenTheRequestCarriesNoFetchMode_ReturnsNoBodyOfItsOwn()
    {
        var surface = CreateSurface(CreateStrictMock<RateLimitScope>().Object);

        var body = surface.GetRefusalBody(CreateContext(fetchMode: null), TimeSpan.FromSeconds(5));

        Assert.Null(body);
    }

    #endregion
}
