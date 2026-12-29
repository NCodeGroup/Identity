// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using NCode.Buffers;
using NCode.Coordination;
using NCode.Identity.AspNetCore;
using NCode.Identity.Registration.AspNetCore;
using NCode.LiveCollections;
using Xunit;

namespace NCode.Identity.RateLimiting.Tests;

public sealed class RateLimitRootEndpointGroupConventionTests : BaseTests
{
    private const string GroupName = "limited";

    private const string OtherSurfaceName = "other";

    #region Scaffolding

    // Every request to the group's surface counts in one partition of a fixed one-minute window.
    private static RateLimitDescriptor CreateDescriptor(string surface) =>
        new()
        {
            Name = $"{surface}_requests",
            Surfaces = [surface],
            Stage = RateLimitStages.Request,
            Window = TimeSpan.FromMinutes(1),
            PartitionValueSelector = static _ => string.Empty,
        };

    // The host maps the registered groups as a host's MapEndpointGroups() does, over the in-process coordination
    // provider's counters.
    private static WebApplication CreateApplication(
        TestEndpointGroup group,
        TestEndpointProvider provider
    )
    {
        var builder = WebApplication.CreateSlimBuilder();
        var serviceCollection = builder.Services;
        var binding = new ProviderBinding(InProcessCoordinationBuilderExtensions.ProviderName);
        serviceCollection.AddCoordination(coordination =>
            coordination.AddInProcessProvider().UseSingleNode().Bind(binding)
        );
        serviceCollection.AddRateLimitingServices();
        serviceCollection.AddEndpointGroupRouting();
        serviceCollection.AddSingleton<IEndpointGroup>(group);
        serviceCollection.AddKeyedSingleton<IEndpointProvider>(group.Name, provider);

        var keyspace = new Keyspace("test", "rate-limits");
        var scope = new TestRateLimitScope(keyspace, limit: 1);
        foreach (var surface in new[] { GroupName, OtherSurfaceName })
        {
            var surfaceInstance = new TestRateLimitSurface(surface, scope);
            serviceCollection.AddSingleton<IRateLimitSurface>(surfaceInstance);
            var descriptor = CreateDescriptor(surface);
            var dataSource = new StaticDataSource<RateLimitDescriptor>([descriptor]);
            serviceCollection.AddSingleton<ICollectionDataSource<RateLimitDescriptor>>(dataSource);
        }

        var application = builder.Build();
        application.MapEndpointGroups();
        return application;
    }

    private static RouteEndpoint GetEndpoint(WebApplication application) =>
        ((IEndpointRouteBuilder)application)
            .DataSources.SelectMany(dataSource => dataSource.Endpoints)
            .OfType<RouteEndpoint>()
            .Single();

    private static async ValueTask<HttpResponse> SendAsync(
        WebApplication application,
        RouteEndpoint endpoint,
        CancellationToken cancellationToken
    )
    {
        var scope = application.Services.CreateAsyncScope();
        await using var _ = scope;
        var httpContext = new DefaultHttpContext
        {
            RequestServices = scope.ServiceProvider,
            RequestAborted = cancellationToken,
        };
        httpContext.Response.Body = new MemoryStream();
        httpContext.SetEndpoint(endpoint);

        var requestDelegate = endpoint.RequestDelegate;
        Assert.NotNull(requestDelegate);
        await requestDelegate(httpContext);

        return httpContext.Response;
    }

    private static string ReadBody(HttpResponse response)
    {
        var body = (MemoryStream)response.Body;
        return SecureEncoding.UTF8.GetString(body.ToArray());
    }

    #endregion

    #region Apply Tests

    [Fact]
    public async Task Apply_WhenAGroupHasNoRateLimitingCodeOfItsOwn_RefusesARequestOverItsSurfacesLimitBeforeTheEndpointRuns()
    {
        var group = new TestEndpointGroup(GroupName);
        await using var application = CreateApplication(group, new TestEndpointProvider());
        var endpoint = GetEndpoint(application);

        var admitted = await SendAsync(application, endpoint, CancellationToken.None);
        var refused = await SendAsync(application, endpoint, CancellationToken.None);

        Assert.Equal(GroupName, endpoint.RateLimiting?.Surface);
        Assert.Equal(StatusCodes.Status200OK, admitted.StatusCode);
        Assert.Equal(TestEndpointProvider.Body, ReadBody(admitted));
        Assert.Equal(StatusCodes.Status429TooManyRequests, refused.StatusCode);
        Assert.False(string.IsNullOrEmpty(refused.Headers[HeaderNames.RetryAfter].ToString()));
        Assert.Equal("no-store", refused.Headers[HeaderNames.CacheControl].ToString());
        Assert.Equal(TestRateLimitSurface.RefusalBody, ReadBody(refused));
    }

    [Fact]
    public async Task Apply_WhenTheGroupOptsOut_LeavesItsEndpointsUnlimited()
    {
        var group = new TestEndpointGroup(
            GroupName,
            static routeGroup => routeGroup.WithoutRateLimiting()
        );
        await using var application = CreateApplication(group, new TestEndpointProvider());
        var endpoint = GetEndpoint(application);

        var first = await SendAsync(application, endpoint, CancellationToken.None);
        var second = await SendAsync(application, endpoint, CancellationToken.None);

        Assert.Same(RateLimitingMetadata.Disabled, endpoint.RateLimiting);
        Assert.Equal(StatusCodes.Status200OK, first.StatusCode);
        Assert.Equal(StatusCodes.Status200OK, second.StatusCode);
    }

    [Fact]
    public async Task Apply_WhenAnEndpointNamesAnotherSurface_CountsItInThatSurface()
    {
        var group = new TestEndpointGroup(GroupName);
        var provider = new TestEndpointProvider(static endpoint =>
            endpoint.WithRateLimiting(OtherSurfaceName)
        );
        await using var application = CreateApplication(group, provider);
        var endpoint = GetEndpoint(application);

        await SendAsync(application, endpoint, CancellationToken.None);
        var refused = await SendAsync(application, endpoint, CancellationToken.None);

        Assert.Equal(OtherSurfaceName, endpoint.RateLimiting?.Surface);
        Assert.Equal(StatusCodes.Status429TooManyRequests, refused.StatusCode);
    }

    #endregion

    private sealed class StaticDataSource<T>(IEnumerable<T> items) : ICollectionDataSource<T>
    {
        public IEnumerable<T> Collection { get; } = items;

        public IChangeToken GetChangeToken() => NullChangeToken.Singleton;
    }
}
