// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NCode.Identity.AspNetCore;
using Xunit;

namespace NCode.Identity.RateLimiting.Tests;

public sealed class RateLimitGateConventionBuilderExtensionsTests : BaseTests
{
    private const string SurfaceName = "surface";

    #region Scaffolding

    private static Endpoint GetEndpoint(WebApplication application) =>
        ((IEndpointRouteBuilder)application)
            .DataSources.SelectMany(dataSource => dataSource.Endpoints)
            .Single();

    #endregion

    #region WithRateLimiting Tests

    [Fact]
    public async Task WithRateLimiting_OnARouteGroup_NamesTheSurfaceOnItsEndpoints()
    {
        await using var application = WebApplication.CreateSlimBuilder().Build();

        application.MapGroup("/group").WithRateLimiting(SurfaceName).MapGet("/", static () => "ok");

        var endpoint = GetEndpoint(application);
        Assert.Equal(SurfaceName, endpoint.RateLimiting?.Surface);
    }

    [Fact]
    public async Task WithRateLimiting_WhenAnEndpointOfTheGroupOptsOut_TheEndpointIsNotLimited()
    {
        await using var application = WebApplication.CreateSlimBuilder().Build();

        application
            .MapGroup("/group")
            .WithRateLimiting(SurfaceName)
            .MapGet("/", static () => "ok")
            .WithoutRateLimiting();

        var endpoint = GetEndpoint(application);
        Assert.Same(RateLimitingMetadata.Disabled, endpoint.RateLimiting);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task WithRateLimiting_WhenTheSurfaceIsBlank_Throws(string surface)
    {
        await using var application = WebApplication.CreateSlimBuilder().Build();
        var group = application.MapGroup("/group");

        Assert.Throws<ArgumentException>(() => group.WithRateLimiting(surface));
    }

    #endregion
}
