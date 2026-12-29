// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using NCode.Identity.RateLimiting;

namespace NCode.Identity.OpenId.Management.RateLimiting;

public sealed class ManagementRateLimitSurfaceTests : IDisposable
{
    private MockRepository MockRepository { get; } = new(MockBehavior.Strict);

    private Mock<IHostRateLimitScopeProvider> MockHostScopes { get; }

    private RateLimitScope Scope { get; }

    public ManagementRateLimitSurfaceTests()
    {
        MockHostScopes = MockRepository.Create<IHostRateLimitScopeProvider>();
        Scope = MockRepository.Create<RateLimitScope>().Object;
        MockHostScopes
            .Setup(x => x.GetScope(ManagementRateLimits.Surface))
            .Returns(Scope)
            .Verifiable();
    }

    public void Dispose() => MockRepository.Verify();

    #region Name Tests

    [Fact]
    public void Name_Always_IsTheApiSurface()
    {
        var surface = new ManagementRateLimitSurface(MockHostScopes.Object);

        Assert.Equal("api", surface.Name);
    }

    #endregion

    #region GetScopeAsync Tests

    [Fact]
    public async Task GetScopeAsync_Always_ReturnsTheHostScopeOfTheApiSurface()
    {
        var surface = new ManagementRateLimitSurface(MockHostScopes.Object);

        var scope = await surface.GetScopeAsync(new DefaultHttpContext(), CancellationToken.None);

        Assert.Same(Scope, scope);
    }

    #endregion

    #region GetRefusalBody Tests

    [Fact]
    public void GetRefusalBody_Always_ReturnsATooManyRequestsProblem()
    {
        var surface = new ManagementRateLimitSurface(MockHostScopes.Object);

        var body = surface.GetRefusalBody(new DefaultHttpContext(), TimeSpan.FromSeconds(5));

        var problem = Assert.IsType<ProblemHttpResult>(body);
        Assert.Equal(StatusCodes.Status429TooManyRequests, problem.StatusCode);
    }

    #endregion
}
