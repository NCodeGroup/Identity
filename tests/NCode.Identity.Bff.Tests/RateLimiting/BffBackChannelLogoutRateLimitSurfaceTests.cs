// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using NCode.Identity.Bff.RateLimiting;
using NCode.Identity.RateLimiting;
using Xunit;

namespace NCode.Identity.Bff.Tests.RateLimiting;

public sealed class BffBackChannelLogoutRateLimitSurfaceTests : BaseTests
{
    #region Scaffolding

    private BffBackChannelLogoutRateLimitSurface CreateSurface(RateLimitScope scope)
    {
        var mockHostScopes = CreateStrictMock<IHostRateLimitScopeProvider>();
        mockHostScopes
            .Setup(x => x.GetScope(BffRateLimits.BackChannelLogoutSurface))
            .Returns(scope)
            .Verifiable();
        return new BffBackChannelLogoutRateLimitSurface(mockHostScopes.Object);
    }

    #endregion

    #region Name Tests

    [Fact]
    public void Name_Always_IsTheBackChannelLogoutSurface()
    {
        var surface = CreateSurface(CreateStrictMock<RateLimitScope>().Object);

        Assert.Equal("bff-backchannel-logout", surface.Name);
    }

    #endregion

    #region GetScopeAsync Tests

    [Fact]
    public async Task GetScopeAsync_Always_ReturnsTheHostScopeOfTheBackChannelLogoutSurface()
    {
        var expected = CreateStrictMock<RateLimitScope>().Object;
        var surface = CreateSurface(expected);

        var scope = await surface.GetScopeAsync(new DefaultHttpContext(), CancellationToken.None);

        Assert.Same(expected, scope);
    }

    #endregion

    #region GetRefusalBody Tests

    [Fact]
    public void GetRefusalBody_WhenTheRequestIsANavigation_ReturnsNoBodyOfItsOwn()
    {
        var surface = CreateSurface(CreateStrictMock<RateLimitScope>().Object);
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["Sec-Fetch-Mode"] = "navigate";

        var body = surface.GetRefusalBody(httpContext, TimeSpan.FromSeconds(5));

        Assert.Null(body);
    }

    #endregion
}
