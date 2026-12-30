// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using Microsoft.Extensions.Time.Testing;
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

    private const string ResolvedSurfaceName = "resolved";

    private const string BodilessSurfaceName = "bodiless";

    /// <summary>
    /// Gets the clock of the host, which stands still one second before a minute turns until a test moves it, so every
    /// request of a test counts in one fixed one-minute window however long the test takes between them.
    /// </summary>
    private FakeTimeProvider TimeProvider { get; } =
        new(new DateTimeOffset(2026, 1, 2, 3, 4, 59, TimeSpan.Zero));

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
    // provider's counters, on the test's clock.
    private WebApplication CreateApplication(TestEndpointGroup group, TestEndpointProvider provider)
    {
        var builder = WebApplication.CreateSlimBuilder();
        var serviceCollection = builder.Services;
        serviceCollection.AddSingleton<TimeProvider>(TimeProvider);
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
        IRateLimitSurface[] surfaces =
        [
            new TestRateLimitSurface(GroupName, scope),
            new TestRateLimitSurface(OtherSurfaceName, scope),
            new ResolvedScopeRateLimitSurface(ResolvedSurfaceName, scope),
            new BodilessRateLimitSurface(BodilessSurfaceName, scope),
        ];
        foreach (var surface in surfaces)
        {
            serviceCollection.AddSingleton(surface);
            var descriptor = CreateDescriptor(surface.Name);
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
    public async Task Apply_WhenTheMinuteTurnsBetweenTwoRequests_AdmitsBoth()
    {
        // The one test that moves the clock: the other tests' requests share one window only because it stands still.
        var group = new TestEndpointGroup(GroupName);
        await using var application = CreateApplication(group, new TestEndpointProvider());
        var endpoint = GetEndpoint(application);

        var first = await SendAsync(application, endpoint, CancellationToken.None);
        TimeProvider.Advance(TimeSpan.FromSeconds(1));
        var second = await SendAsync(application, endpoint, CancellationToken.None);

        Assert.Equal(StatusCodes.Status200OK, first.StatusCode);
        Assert.Equal(StatusCodes.Status200OK, second.StatusCode);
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

    [Fact]
    public async Task Apply_WhenAnEndpointGateResolvesTheScopeBeforeWithRateLimiting_CountsTheRequestAtTheEndpointsGate()
    {
        // The root group's gate runs first and finds no scope, so the gate WithRateLimiting adds after the endpoint's
        // own gate judges the request.
        var group = new TestEndpointGroup(GroupName);
        var provider = new TestEndpointProvider(static endpoint =>
            endpoint
                .AddEndpointGate<RouteHandlerBuilder, ScopeResolvingGate>()
                .WithRateLimiting(ResolvedSurfaceName)
        );
        await using var application = CreateApplication(group, provider);
        var endpoint = GetEndpoint(application);

        var admitted = await SendAsync(application, endpoint, CancellationToken.None);
        var refused = await SendAsync(application, endpoint, CancellationToken.None);

        Assert.Equal(ResolvedSurfaceName, endpoint.RateLimiting?.Surface);
        Assert.Equal(StatusCodes.Status200OK, admitted.StatusCode);
        Assert.Equal(StatusCodes.Status429TooManyRequests, refused.StatusCode);
    }

    [Fact]
    public async Task Apply_WhenTheSurfaceWritesNoBody_AnswersAProblemDocumentThatRepeatsRetryAfter()
    {
        var group = new TestEndpointGroup(GroupName);
        var provider = new TestEndpointProvider(static endpoint =>
            endpoint.WithRateLimiting(BodilessSurfaceName)
        );
        await using var application = CreateApplication(group, provider);
        var endpoint = GetEndpoint(application);

        await SendAsync(application, endpoint, CancellationToken.None);
        var refused = await SendAsync(application, endpoint, CancellationToken.None);

        var body = ReadBody(refused);
        var document = JsonElement.Parse(body);
        var retryAfterSeconds = document.GetProperty(RetryAfterProblem.MemberName).GetInt64();
        var expectedRetryAfter = retryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        Assert.Equal(StatusCodes.Status429TooManyRequests, refused.StatusCode);
        Assert.Equal("application/problem+json", refused.ContentType);
        Assert.Equal(expectedRetryAfter, refused.Headers[HeaderNames.RetryAfter].ToString());
    }

    [Fact]
    public async Task Apply_WhenTheGroupLimitsItselfBeforeItsOwnGate_RefusesBeforeThatGateAndJudgesTheRequestOnce()
    {
        // The group judges its surface before its own gate, as the management API does before it authenticates its
        // caller; the gate the convention adds after the group's gates leaves the judged request be, so the first
        // request spends one count of the limit of one.
        var group = new TestEndpointGroup(
            GroupName,
            static routeGroup =>
                routeGroup
                    .WithRateLimiting(GroupName)
                    .AddEndpointGate<RouteGroupBuilder, MarkingGate>()
        );
        await using var application = CreateApplication(group, new TestEndpointProvider());
        var endpoint = GetEndpoint(application);

        var admitted = await SendAsync(application, endpoint, CancellationToken.None);
        var refused = await SendAsync(application, endpoint, CancellationToken.None);

        Assert.Equal(StatusCodes.Status200OK, admitted.StatusCode);
        Assert.Equal(MarkingGate.HeaderValue, admitted.Headers[MarkingGate.HeaderName].ToString());
        Assert.Equal(StatusCodes.Status429TooManyRequests, refused.StatusCode);
        Assert.False(refused.Headers.ContainsKey(MarkingGate.HeaderName));
    }

    #endregion

    /// <summary>
    /// A gate that marks each request it runs for with a response header, so a test sees whether it ran.
    /// </summary>
    private sealed class MarkingGate : IEndpointGate
    {
        /// <summary>
        /// The name of the header the gate sets.
        /// </summary>
        public const string HeaderName = "X-Marking-Gate";

        /// <summary>
        /// The value of the header the gate sets.
        /// </summary>
        public const string HeaderValue = "ran";

        /// <inheritdoc />
        public ValueTask<IResult?> InvokeAsync(
            HttpContext httpContext,
            CancellationToken cancellationToken
        )
        {
            httpContext.Response.Headers[HeaderName] = HeaderValue;
            return ValueTask.FromResult<IResult?>(null);
        }
    }

    // The gate that resolves what the resolved surface counts in, as a gate that resolves a request's tenant does.
    private sealed class ScopeResolvingGate : IEndpointGate
    {
        public static object ResolvedKey { get; } = new();

        public ValueTask<IResult?> InvokeAsync(
            HttpContext httpContext,
            CancellationToken cancellationToken
        )
        {
            httpContext.Items[ResolvedKey] = true;
            return ValueTask.FromResult<IResult?>(null);
        }
    }

    // A surface that counts a request only once ScopeResolvingGate has resolved it.
    private sealed class ResolvedScopeRateLimitSurface(string name, RateLimitScope scope)
        : IRateLimitSurface
    {
        private RateLimitScope Scope { get; } = scope;

        public string Name { get; } = name;

        public ValueTask<RateLimitScope?> GetScopeAsync(
            HttpContext httpContext,
            CancellationToken cancellationToken
        )
        {
            var resolved = httpContext.Items.ContainsKey(ScopeResolvingGate.ResolvedKey);
            return ValueTask.FromResult(resolved ? Scope : null);
        }

        public IResult? GetRefusalBody(HttpContext httpContext, TimeSpan retryAfter) =>
            Results.Text(TestRateLimitSurface.RefusalBody);
    }

    // A surface that counts every request in one scope and writes no body of its own.
    private sealed class BodilessRateLimitSurface(string name, RateLimitScope scope)
        : IRateLimitSurface
    {
        private RateLimitScope Scope { get; } = scope;

        public string Name { get; } = name;

        public ValueTask<RateLimitScope?> GetScopeAsync(
            HttpContext httpContext,
            CancellationToken cancellationToken
        ) => ValueTask.FromResult<RateLimitScope?>(Scope);

        public IResult? GetRefusalBody(HttpContext httpContext, TimeSpan retryAfter) => null;
    }

    private sealed class StaticDataSource<T>(IEnumerable<T> items) : ICollectionDataSource<T>
    {
        public IEnumerable<T> Collection { get; } = items;

        public IChangeToken GetChangeToken() => NullChangeToken.Singleton;
    }
}
