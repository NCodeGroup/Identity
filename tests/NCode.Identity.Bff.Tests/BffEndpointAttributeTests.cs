// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.AspNetCore;
using Xunit;

namespace NCode.Identity.Bff.Tests;

/// <summary>
/// Proves that <see cref="BffApiAttribute"/>, <see cref="BffPageAttribute"/> and <see cref="BffHubAttribute"/> on a
/// controller, an action, a hub class or a route handler limit its endpoints by the <c>bff</c> rate-limit surface with
/// nothing on the mapping, and that <c>WithoutRateLimiting()</c> on the mapping opts them out.
/// </summary>
public sealed class BffEndpointAttributeTests : BaseTests
{
    #region Scaffolding

    private static WebApplication CreateApplication(Type? controllerType = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        var serviceCollection = builder.Services;
        serviceCollection.AddSignalR();
        serviceCollection
            .AddControllers()
            .ConfigureApplicationPartManager(manager =>
            {
                manager.FeatureProviders.Clear();
                if (controllerType is not null)
                    manager.FeatureProviders.Add(new SingleControllerProvider(controllerType));
            });
        return builder.Build();
    }

    private static List<RouteEndpoint> GetEndpoints(IEndpointRouteBuilder endpoints) =>
        endpoints.DataSources.SelectMany(x => x.Endpoints).OfType<RouteEndpoint>().ToList();

    #endregion

    #region BffApiAttribute Tests

    [Fact]
    public async Task BffApi_OnAController_LimitsEachOfItsActions()
    {
        await using var application = CreateApplication(typeof(ApiController));

        application.MapControllers();

        var endpoints = GetEndpoints(application);
        Assert.Equal(2, endpoints.Count);
        Assert.All(
            endpoints,
            endpoint => Assert.Equal(BffRateLimits.Surface, endpoint.RateLimiting?.Surface)
        );
    }

    [Fact]
    public async Task BffApi_WhenTheMappingOptsOut_LeavesTheActionsUnlimited()
    {
        await using var application = CreateApplication(typeof(ApiController));

        application.MapControllers().WithoutRateLimiting();

        Assert.All(
            GetEndpoints(application),
            endpoint => Assert.Same(RateLimitingMetadata.Disabled, endpoint.RateLimiting)
        );
    }

    [Fact]
    public async Task BffApi_OnARouteHandler_LimitsItsEndpoint()
    {
        await using var application = CreateApplication();

        application.MapGet("/handler", [BffApi] () => "handler");

        var endpoint = Assert.Single(GetEndpoints(application));
        Assert.Equal(BffRateLimits.Surface, endpoint.RateLimiting?.Surface);
    }

    #endregion

    #region BffPageAttribute Tests

    [Fact]
    public async Task BffPage_OnAnAction_LimitsThatActionAlone()
    {
        await using var application = CreateApplication(typeof(PageController));

        application.MapControllers();

        var endpoints = GetEndpoints(application);
        var page = Assert.Single(endpoints, x => x.RoutePattern.RawText == "pages/marked");
        var other = Assert.Single(endpoints, x => x.RoutePattern.RawText == "pages/unmarked");
        Assert.Equal(BffRateLimits.Surface, page.RateLimiting?.Surface);
        Assert.Null(other.RateLimiting);
    }

    #endregion

    #region BffHubAttribute Tests

    [Fact]
    public async Task BffHub_OnAHubClass_LimitsItsNegotiateAndItsConnectEndpoint()
    {
        await using var application = CreateApplication();

        application.MapHub<MarkedHub>("/hub");

        var endpoints = GetEndpoints(application);
        Assert.Contains(endpoints, x => x.RoutePattern.RawText == "/hub/negotiate");
        Assert.Contains(endpoints, x => x.RoutePattern.RawText == "/hub");
        Assert.All(
            endpoints,
            endpoint => Assert.Equal(BffRateLimits.Surface, endpoint.RateLimiting?.Surface)
        );
    }

    #endregion

    /// <summary>
    /// Provides one controller type, which application parts would not discover because it is nested.
    /// </summary>
    private sealed class SingleControllerProvider(Type controllerType)
        : IApplicationFeatureProvider<ControllerFeature>
    {
        /// <inheritdoc />
        public void PopulateFeature(IEnumerable<ApplicationPart> parts, ControllerFeature feature)
        {
            var controllerTypeInfo = controllerType.GetTypeInfo();
            feature.Controllers.Add(controllerTypeInfo);
        }
    }

    /// <summary>
    /// A controller whose class carries the mark.
    /// </summary>
    [BffApi]
    [Route("api")]
    private sealed class ApiController : ControllerBase
    {
        [HttpGet("first")]
        public IActionResult GetFirst() => Ok();

        [HttpGet("second")]
        public IActionResult GetSecond() => Ok();
    }

    /// <summary>
    /// A controller one of whose actions carries the mark.
    /// </summary>
    [Route("pages")]
    private sealed class PageController : ControllerBase
    {
        [BffPage]
        [HttpGet("marked")]
        public IActionResult GetMarked() => Ok();

        [HttpGet("unmarked")]
        public IActionResult GetUnmarked() => Ok();
    }

    /// <summary>
    /// A hub whose class carries the mark.
    /// </summary>
    [BffHub]
    private sealed class MarkedHub : Hub;
}
