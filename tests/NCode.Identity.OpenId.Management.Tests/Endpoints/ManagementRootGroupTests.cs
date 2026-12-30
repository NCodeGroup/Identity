// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.AspNetCore;
using NCode.Identity.OpenId.Management.RateLimiting;
using NCode.Identity.RateLimiting;

namespace NCode.Identity.OpenId.Management.Endpoints;

public class ManagementRootGroupTests
{
    private static RouteEndpoint GetEndpoint(WebApplication app, string rawText)
    {
        var endpoints = ((IEndpointRouteBuilder)app)
            .DataSources.SelectMany(dataSource => dataSource.Endpoints)
            .OfType<RouteEndpoint>()
            .ToList();
        return Assert.Single(endpoints, endpoint => endpoint.RoutePattern.RawText == rawText);
    }

    #region ConfigureRoutes Tests

    [Fact]
    public async Task ConfigureRoutes_Always_LimitsARoutesRequestBodyToOneMebibyte()
    {
        await using var app = WebApplication.CreateSlimBuilder().Build();
        var group = app.MapGroup("/api");
        new ManagementRootGroup().ConfigureRoutes(group);
        group.MapPost("/ordinary", () => TypedResults.Ok());

        var endpoint = GetEndpoint(app, "/api/ordinary");

        Assert.Equal(
            1024 * 1024,
            endpoint.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize
        );
    }

    [Fact]
    public async Task ConfigureRoutes_WithARouteThatSetsItsOwnLimit_KeepsTheRoutesLimit()
    {
        await using var app = WebApplication.CreateSlimBuilder().Build();
        var group = app.MapGroup("/api");
        new ManagementRootGroup().ConfigureRoutes(group);
        group
            .MapPost("/large", () => TypedResults.Ok())
            .WithMetadata(new RequestSizeLimitAttribute(4L * 1024 * 1024));

        var endpoint = GetEndpoint(app, "/api/large");

        Assert.Equal(
            4L * 1024 * 1024,
            endpoint.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize
        );
    }

    [Fact]
    public async Task ConfigureRoutes_Always_LimitsItsRoutesByTheApiSurfaceAndDeclaresTooManyRequests()
    {
        await using var app = WebApplication.CreateSlimBuilder().Build();
        var group = app.MapGroup("/api");
        new ManagementRootGroup().ConfigureRoutes(group);
        group.MapGet("/ordinary", () => TypedResults.Ok());

        var endpoint = GetEndpoint(app, "/api/ordinary");

        Assert.Equal(ManagementRateLimits.Surface, endpoint.RateLimiting?.Surface);
        Assert.Contains(
            endpoint.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>(),
            metadata =>
                metadata.StatusCode == StatusCodes.Status429TooManyRequests
                && metadata.Type == typeof(ProblemDetails)
        );
    }

    [Fact]
    public async Task ConfigureRoutes_WhenTheRateLimitGateRefuses_AnswersBeforeTheCallerGateRuns()
    {
        // The caller gate's services are not registered, so creating that gate would throw: the refusal is answered by
        // the rate-limit gate the group runs first.
        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddSingleton<IRateLimitGate, RefusingRateLimitGate>();
        await using var app = builder.Build();
        var group = app.MapGroup("/api");
        new ManagementRootGroup().ConfigureRoutes(group);
        group.MapGet("/ordinary", () => TypedResults.Ok());
        var endpoint = GetEndpoint(app, "/api/ordinary");
        await using var scope = app.Services.CreateAsyncScope();
        var httpContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        httpContext.SetEndpoint(endpoint);

        var requestDelegate = endpoint.RequestDelegate;
        Assert.NotNull(requestDelegate);
        await requestDelegate(httpContext);

        Assert.Equal(StatusCodes.Status429TooManyRequests, httpContext.Response.StatusCode);
    }

    #endregion

    /// <summary>
    /// A rate-limit gate that refuses every request with <c>429 Too Many Requests</c>.
    /// </summary>
    private sealed class RefusingRateLimitGate : IRateLimitGate
    {
        /// <inheritdoc />
        public ValueTask<IResult?> InvokeAsync(
            HttpContext httpContext,
            CancellationToken cancellationToken
        )
        {
            IResult result = TypedResults.StatusCode(StatusCodes.Status429TooManyRequests);
            return ValueTask.FromResult<IResult?>(result);
        }

        /// <inheritdoc />
        public ValueTask<IResult?> JudgeAsync(
            HttpContext httpContext,
            string stage,
            object? subject,
            CancellationToken cancellationToken
        ) => InvokeAsync(httpContext, cancellationToken);
    }
}
