// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using NCode.Identity.AspNetCore;
using NCode.Identity.RateLimiting;

namespace NCode.Identity.OpenId.Setup.RateLimiting;

public sealed class SetupRateLimitSurfaceTests : IDisposable
{
    private MockRepository MockRepository { get; } = new(MockBehavior.Strict);

    private Mock<IHostRateLimitScopeProvider> MockHostScopes { get; }

    private Mock<ISetupSurfaceGate> MockSurfaceGate { get; }

    private RateLimitScope Scope { get; }

    public SetupRateLimitSurfaceTests()
    {
        MockHostScopes = MockRepository.Create<IHostRateLimitScopeProvider>();
        MockSurfaceGate = MockRepository.Create<ISetupSurfaceGate>();
        Scope = MockRepository.Create<RateLimitScope>().Object;
    }

    public void Dispose() => MockRepository.Verify();

    #region Helpers

    /// <summary>
    /// Creates the surface under test, which reads the host scope of the setup surface once, as it is created.
    /// </summary>
    /// <returns>The <see cref="SetupRateLimitSurface"/>.</returns>
    private SetupRateLimitSurface CreateSurface()
    {
        MockHostScopes.Setup(x => x.GetScope("setup")).Returns(Scope).Verifiable(Times.Once());
        return new SetupRateLimitSurface(MockHostScopes.Object, MockSurfaceGate.Object);
    }

    /// <summary>
    /// Creates the context of a request with a method.
    /// </summary>
    /// <param name="method">The method of the request.</param>
    /// <returns>The <see cref="DefaultHttpContext"/>.</returns>
    private static DefaultHttpContext CreateHttpContext(string method)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Method = method;
        return httpContext;
    }

    #endregion

    #region Name Tests

    [Fact]
    public void Name_Always_IsTheSetupSurface()
    {
        var surface = CreateSurface();

        Assert.Equal("setup", surface.Name);
    }

    #endregion

    #region GetScopeAsync Tests

    [Fact]
    public async Task GetScopeAsync_WhenAPostIsServed_ReturnsTheHostScopeOfTheSetupSurface()
    {
        var surface = CreateSurface();
        var httpContext = CreateHttpContext(HttpMethods.Post);
        MockSurfaceGate
            .Setup(x => x.IsServedAsync(httpContext, CancellationToken.None))
            .ReturnsAsync(true)
            .Verifiable(Times.Once());

        var scope = await surface.GetScopeAsync(httpContext, CancellationToken.None);

        Assert.Same(Scope, scope);
    }

    [Fact]
    public async Task GetScopeAsync_WhenAPostIsNotServed_ReturnsNull()
    {
        var surface = CreateSurface();
        var httpContext = CreateHttpContext(HttpMethods.Post);
        MockSurfaceGate
            .Setup(x => x.IsServedAsync(httpContext, CancellationToken.None))
            .ReturnsAsync(false)
            .Verifiable(Times.Once());

        var scope = await surface.GetScopeAsync(httpContext, CancellationToken.None);

        Assert.Null(scope);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("HEAD")]
    public async Task GetScopeAsync_WhenTheRequestIsNotAPost_ReturnsNullWithoutAskingTheSurfaceGate(
        string method
    )
    {
        var surface = CreateSurface();

        var scope = await surface.GetScopeAsync(CreateHttpContext(method), CancellationToken.None);

        Assert.Null(scope);
    }

    [Fact]
    public async Task GetScopeAsync_WhenTheHttpContextIsNull_Throws()
    {
        var surface = CreateSurface();

        await Assert.ThrowsAsync<ArgumentNullException>(async () =>
            await surface.GetScopeAsync(null!, CancellationToken.None)
        );
    }

    #endregion

    #region GetRefusalBody Tests

    [Fact]
    public void GetRefusalBody_Always_ReturnsATooManyRequestsProblemThatStatesTheWait()
    {
        var surface = CreateSurface();
        var httpContext = new DefaultHttpContext();

        var body = surface.GetRefusalBody(httpContext, TimeSpan.FromSeconds(2.5));

        var problem = Assert.IsType<ProblemHttpResult>(body);
        Assert.Equal(StatusCodes.Status429TooManyRequests, problem.StatusCode);
        Assert.Equal("Too Many Requests", problem.ProblemDetails.Title);
        Assert.Equal(
            "Too many setup attempts. Try again in 3 seconds.",
            problem.ProblemDetails.Detail
        );
        Assert.Equal(3L, problem.ProblemDetails.Extensions[RetryAfterProblem.MemberName]);
        Assert.Equal("3", httpContext.Response.Headers.RetryAfter.ToString());
    }

    [Fact]
    public void GetRefusalBody_WhenTheHttpContextIsNull_Throws()
    {
        var surface = CreateSurface();

        Assert.Throws<ArgumentNullException>(() =>
            surface.GetRefusalBody(null!, TimeSpan.FromSeconds(1))
        );
    }

    #endregion

    #region GetRefusalDetail Tests

    [Theory]
    [InlineData(1L, "Too many setup attempts. Try again in 1 second.")]
    [InlineData(2L, "Too many setup attempts. Try again in 2 seconds.")]
    public void GetRefusalDetail_Always_StatesTheWaitInSeconds(long seconds, string expected)
    {
        var detail = SetupRateLimitSurface.GetRefusalDetail(seconds);

        Assert.Equal(expected, detail);
    }

    #endregion
}
