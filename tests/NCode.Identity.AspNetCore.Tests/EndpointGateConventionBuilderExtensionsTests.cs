// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NCode.Buffers;
using Xunit;

namespace NCode.Identity.AspNetCore.Tests;

public class EndpointGateConventionBuilderExtensionsTests
{
    private static async ValueTask<WebApplication> CreateAppAsync(
        Action<IServiceCollection>? configureServices,
        Action<WebApplication> mapRoutes,
        CancellationToken cancellationToken = default
    )
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        configureServices?.Invoke(builder.Services);

        var app = builder.Build();
        mapRoutes(app);

        await app.StartAsync(cancellationToken);

        return app;
    }

    private static async ValueTask<HttpResponseMessage> PostAsync(
        HttpClient client,
        string path,
        string body,
        CancellationToken cancellationToken = default
    )
    {
        using var content = new StringContent(body, SecureEncoding.UTF8, "application/json");
        return await client.PostAsync(path, content, cancellationToken);
    }

    private static Ok HandleRequest(JsonElement payload) => TypedResults.Ok();

    #region AddEndpointGate Tests

    [Fact]
    public async Task AddEndpointGate_WhenTheGateRefuses_AnswersBeforeTheBodyBinds()
    {
        await using var app = await CreateAppAsync(
            configureServices: null,
            mapRoutes: webApplication =>
            {
                var route = webApplication.MapPost("/gated", HandleRequest);
                route.AddEndpointGate<RouteHandlerBuilder, RefusingGate>();
            }
        );
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/gated", "{");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task AddEndpointGate_WhenTheGateLetsTheRequestThrough_RunsTheEndpoint()
    {
        await using var app = await CreateAppAsync(
            configureServices: null,
            mapRoutes: webApplication =>
            {
                var route = webApplication.MapPost("/gated", HandleRequest);
                route.AddEndpointGate<RouteHandlerBuilder, PassingGate>();
            }
        );
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/gated", """{"value":"a"}""");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task AddEndpointGate_OnAGroupAndItsRoute_RunsTheGroupsGateFirst()
    {
        var calls = new List<string>();
        await using var app = await CreateAppAsync(
            configureServices: serviceCollection => serviceCollection.AddSingleton(calls),
            mapRoutes: webApplication =>
            {
                var group = webApplication.MapGroup("/group");
                group.AddEndpointGate<RouteGroupBuilder, GroupGate>();

                var route = group.MapPost("/gated", HandleRequest);
                route.AddEndpointGate<RouteHandlerBuilder, RouteGate>();
            }
        );
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/group/gated", """{"value":"a"}""");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["group", "route"], calls);
    }

    [Fact]
    public async Task AddEndpointGate_WhenTheGateIsAnInterface_RunsTheGateTheRequestServicesResolve()
    {
        await using var app = await CreateAppAsync(
            configureServices: serviceCollection =>
                serviceCollection.AddSingleton<IRegisteredGate, RefusingRegisteredGate>(),
            mapRoutes: webApplication =>
            {
                var route = webApplication.MapPost("/gated", HandleRequest);
                route.AddEndpointGate<RouteHandlerBuilder, IRegisteredGate>();
            }
        );
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/gated", "{");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task AddEndpointGate_OnABuilderThatRunsNoFinallyConventions_RunsEveryGateInOrderBeforeTheEndpoint()
    {
        var calls = new List<string>();
        var builder = new AddOnlyConventionBuilder();
        builder.AddEndpointGate<AddOnlyConventionBuilder, GroupGate>();
        builder.AddEndpointGate<AddOnlyConventionBuilder, RouteGate>();
        var endpoint = builder.Build(_ =>
        {
            calls.Add("endpoint");
            return Task.CompletedTask;
        });
        await using var services = new ServiceCollection()
            .AddSingleton(calls)
            .BuildServiceProvider();
        var httpContext = new DefaultHttpContext { RequestServices = services };

        await endpoint.RequestDelegate!(httpContext);

        Assert.Equal(["group", "route", "endpoint"], calls);
    }

    #endregion

    /// <summary>
    /// A convention builder that, as YARP's does, builds its endpoint with its request delegate and runs only the
    /// conventions added through <see cref="IEndpointConventionBuilder.Add"/>, so it leaves
    /// <see cref="IEndpointConventionBuilder.Finally"/> to the interface's default.
    /// </summary>
    public sealed class AddOnlyConventionBuilder : IEndpointConventionBuilder
    {
        /// <summary>
        /// Gets the conventions added to the builder, in the order they run.
        /// </summary>
        private List<Action<EndpointBuilder>> Conventions { get; } = [];

        /// <inheritdoc />
        public void Add(Action<EndpointBuilder> convention) => Conventions.Add(convention);

        /// <summary>
        /// Builds the endpoint of a request delegate and runs every convention on it.
        /// </summary>
        /// <param name="requestDelegate">The request delegate of the endpoint.</param>
        /// <returns>The built <see cref="Endpoint"/>.</returns>
        public Endpoint Build(RequestDelegate requestDelegate)
        {
            var pattern = RoutePatternFactory.Parse("/proxied");
            var endpointBuilder = new RouteEndpointBuilder(requestDelegate, pattern, order: 0);
            foreach (var convention in Conventions)
                convention(endpointBuilder);

            return endpointBuilder.Build();
        }
    }

    /// <summary>
    /// A gate a test adds by its interface and registers in the services.
    /// </summary>
    public interface IRegisteredGate : IEndpointGate;

    /// <summary>
    /// The registered gate, which refuses every request with <c>403 Forbidden</c>.
    /// </summary>
    public sealed class RefusingRegisteredGate : IRegisteredGate
    {
        /// <inheritdoc />
        public ValueTask<IResult?> InvokeAsync(
            HttpContext httpContext,
            CancellationToken cancellationToken
        )
        {
            IResult? result = TypedResults.StatusCode(StatusCodes.Status403Forbidden);
            return ValueTask.FromResult<IResult?>(result);
        }
    }

    public sealed class RefusingGate : IEndpointGate
    {
        public ValueTask<IResult?> InvokeAsync(
            HttpContext httpContext,
            CancellationToken cancellationToken
        )
        {
            IResult? result = TypedResults.StatusCode(StatusCodes.Status401Unauthorized);
            return ValueTask.FromResult<IResult?>(result);
        }
    }

    public sealed class PassingGate : IEndpointGate
    {
        public ValueTask<IResult?> InvokeAsync(
            HttpContext httpContext,
            CancellationToken cancellationToken
        ) => ValueTask.FromResult<IResult?>(null);
    }

    public sealed class GroupGate(List<string> calls) : IEndpointGate
    {
        public ValueTask<IResult?> InvokeAsync(
            HttpContext httpContext,
            CancellationToken cancellationToken
        )
        {
            calls.Add("group");
            return ValueTask.FromResult<IResult?>(null);
        }
    }

    public sealed class RouteGate(List<string> calls) : IEndpointGate
    {
        public ValueTask<IResult?> InvokeAsync(
            HttpContext httpContext,
            CancellationToken cancellationToken
        )
        {
            calls.Add("route");
            return ValueTask.FromResult<IResult?>(null);
        }
    }
}
