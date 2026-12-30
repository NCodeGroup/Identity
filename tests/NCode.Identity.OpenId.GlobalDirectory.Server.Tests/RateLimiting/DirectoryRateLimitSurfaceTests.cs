// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Moq;
using NCode.Identity.RateLimiting;
using Xunit;

namespace NCode.Identity.OpenId.GlobalDirectory.Server.RateLimiting;

public sealed class DirectoryRateLimitSurfaceTests : IDisposable
{
    /// <summary>
    /// Gets the repository of the strict mocks each test verifies.
    /// </summary>
    private MockRepository MockRepository { get; } = new(MockBehavior.Strict);

    /// <inheritdoc />
    public void Dispose() => MockRepository.Verify();

    #region Scaffolding

    /// <summary>
    /// Creates the surface over a host scope provider that gives the directory surface a scope.
    /// </summary>
    /// <param name="scope">The host scope the provider gives the directory surface.</param>
    /// <returns>The <see cref="DirectoryRateLimitSurface"/>.</returns>
    private DirectoryRateLimitSurface CreateSurface(RateLimitScope scope)
    {
        var mockHostScopes = MockRepository.Create<IHostRateLimitScopeProvider>();
        mockHostScopes
            .Setup(x => x.GetScope(DirectoryRateLimits.Surface))
            .Returns(scope)
            .Verifiable();
        return new DirectoryRateLimitSurface(mockHostScopes.Object);
    }

    #endregion

    #region Name Property Tests

    [Fact]
    public void Name_Always_IsTheDirectorySurface()
    {
        var surface = CreateSurface(MockRepository.Create<RateLimitScope>().Object);

        Assert.Equal("directory", surface.Name);
    }

    #endregion

    #region GetScopeAsync Tests

    [Fact]
    public async Task GetScopeAsync_Always_ReturnsTheHostScopeOfTheDirectorySurface()
    {
        var expected = MockRepository.Create<RateLimitScope>().Object;
        var surface = CreateSurface(expected);

        var scope = await surface.GetScopeAsync(new DefaultHttpContext(), CancellationToken.None);

        Assert.Same(expected, scope);
    }

    #endregion

    #region GetRefusalBody Tests

    [Fact]
    public void GetRefusalBody_Always_ReturnsTheDirectoryRefusalProblem()
    {
        var surface = CreateSurface(MockRepository.Create<RateLimitScope>().Object);

        var body = surface.GetRefusalBody(new DefaultHttpContext(), TimeSpan.FromSeconds(5));

        var problem = Assert.IsType<ProblemHttpResult>(body);
        Assert.Equal(StatusCodes.Status429TooManyRequests, problem.StatusCode);
        Assert.Equal(DirectoryRateLimitRefusal.Detail, problem.ProblemDetails.Detail);
    }

    #endregion
}
