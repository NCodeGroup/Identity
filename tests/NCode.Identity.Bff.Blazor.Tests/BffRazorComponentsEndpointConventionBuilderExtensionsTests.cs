// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moq;
using NCode.Identity.AspNetCore;
using NCode.Identity.RateLimiting;
using Xunit;

namespace NCode.Identity.Bff.Blazor.Tests;

public sealed class BffRazorComponentsEndpointConventionBuilderExtensionsTests
    : BaseTests,
        IAsyncLifetime
{
    private List<WebApplication> Apps { get; } = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var app in Apps)
            await app.DisposeAsync();
    }

    private List<Endpoint> MapComponentEndpoints(IRateLimitGate? rateLimitGate = null)
    {
        var builder = WebApplication.CreateBuilder(
            new WebApplicationOptions { EnvironmentName = Environments.Production }
        );
        builder.Services.AddRazorComponents().AddInteractiveServerComponents();
        if (rateLimitGate is not null)
            builder.Services.AddSingleton(rateLimitGate);

        var app = builder.Build();
        Apps.Add(app);

        app.MapRazorComponents<TestApp>().AddInteractiveServerRenderMode().AsBffComponents();

        return ((IEndpointRouteBuilder)app).DataSources.SelectMany(x => x.Endpoints).ToList();
    }

    #region AsBffComponents Tests

    [Fact]
    public void AsBffComponents_ComponentPage_IsBffPageWithRequirement()
    {
        var endpoints = MapComponentEndpoints();

        var page = Assert.Single(
            endpoints.OfType<RouteEndpoint>(),
            x => x.RoutePattern.RawText == "/test"
        );

        Assert.NotNull(page.Metadata.GetMetadata<BffPageAttribute>());
        Assert.NotNull(page.Metadata.GetMetadata<BffBlazorLibraryRequirement>());
    }

    [Fact]
    public void AsBffComponents_BlazorHub_IsBffHubWithRequirement()
    {
        var endpoints = MapComponentEndpoints();

        Assert.Contains(
            endpoints,
            x =>
                x.Metadata.GetMetadata<HubMetadata>() is not null
                && x.Metadata.GetMetadata<BffHubAttribute>() is not null
                && x.Metadata.GetMetadata<BffBlazorLibraryRequirement>() is not null
        );
    }

    [Fact]
    public void AsBffComponents_FrameworkEndpoint_IsUntouched()
    {
        var endpoints = MapComponentEndpoints();

        Assert.Contains(
            endpoints,
            x =>
                x.Metadata.GetMetadata<BffPageAttribute>() is null
                && x.Metadata.GetMetadata<BffHubAttribute>() is null
                && x.Metadata.GetMetadata<BffBlazorLibraryRequirement>() is null
        );
    }

    [Fact]
    public void AsBffComponents_EveryEndpoint_IsLimitedByTheBffSurface()
    {
        var endpoints = MapComponentEndpoints();

        Assert.NotEmpty(endpoints);
        Assert.All(endpoints, x => Assert.Equal(BffRateLimits.Surface, x.RateLimiting?.Surface));
    }

    [Fact]
    public async Task AsBffComponents_BlazorHub_JudgesItsNegotiateAndItsConnectRequestsAsRequests()
    {
        var mockGate = CreateStrictMock<IRateLimitGate>();
        IResult refusal = TypedResults.StatusCode(StatusCodes.Status429TooManyRequests);
        mockGate
            .Setup(x => x.InvokeAsync(It.IsAny<HttpContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(refusal)
            .Verifiable(Times.Exactly(2));
        var endpoints = MapComponentEndpoints(mockGate.Object);
        var hubEndpoints = endpoints
            .Where(x =>
                x.Metadata.GetMetadata<HubMetadata>() is not null
                || x.Metadata.GetMetadata<NegotiateMetadata>() is not null
            )
            .ToList();
        var services = Apps[0].Services;

        var statusCodes = new List<int>();
        foreach (var endpoint in hubEndpoints)
        {
            var httpContext = new DefaultHttpContext { RequestServices = services };
            httpContext.SetEndpoint(endpoint);
            await endpoint.RequestDelegate!(httpContext);
            statusCodes.Add(httpContext.Response.StatusCode);
        }

        Assert.Equal(
            [StatusCodes.Status429TooManyRequests, StatusCodes.Status429TooManyRequests],
            statusCodes
        );
    }

    #endregion
}
