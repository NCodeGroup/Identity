// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Xunit;

namespace NCode.Identity.AspNetCore.Tests;

public sealed class RateLimitingEndpointConventionBuilderExtensionsTests : BaseTests
{
    #region Scaffolding

    private static Endpoint GetEndpoint(WebApplication application) =>
        ((IEndpointRouteBuilder)application)
            .DataSources.SelectMany(dataSource => dataSource.Endpoints)
            .Single();

    #endregion

    #region WithoutRateLimiting Tests

    [Fact]
    public async Task WithoutRateLimiting_OnARouteGroup_OptsItsEndpointsOut()
    {
        await using var application = WebApplication.CreateSlimBuilder().Build();

        application.MapGroup("/group").WithoutRateLimiting().MapGet("/", static () => "ok");

        var endpoint = GetEndpoint(application);
        Assert.Same(RateLimitingMetadata.Disabled, endpoint.RateLimiting);
    }

    [Fact]
    public async Task WithoutRateLimiting_BeforeAnEndpointNamesASurface_TheSurfaceWins()
    {
        await using var application = WebApplication.CreateSlimBuilder().Build();
        var surface = RateLimitingMetadata.ForSurface("surface");

        application
            .MapGroup("/group")
            .WithoutRateLimiting()
            .MapGet("/", static () => "ok")
            .WithMetadata(surface);

        var endpoint = GetEndpoint(application);
        Assert.Same(surface, endpoint.RateLimiting);
    }

    #endregion
}
