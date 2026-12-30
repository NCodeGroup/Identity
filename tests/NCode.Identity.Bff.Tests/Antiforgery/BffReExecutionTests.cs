// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Moq;
using NCode.Buffers;
using NCode.Identity.AspNetCore;
using NCode.Identity.Bff.Antiforgery;
using NCode.Identity.Bff.Auditing;
using NCode.Identity.Bff.Authentication;
using NCode.Identity.Bff.Cookies;
using NCode.Identity.Bff.Endpoints;
using NCode.Identity.Bff.Sessions;
using NCode.Identity.Bff.Tests.Frontends;
using NCode.Identity.RateLimiting;
using NCode.Jose;
using Xunit;

namespace NCode.Identity.Bff.Tests.Antiforgery;

/// <summary>
/// Runs signed-in requests through ASP.NET Core's re-executing error handlers, <c>UseBff()</c>, authentication and
/// authorization, and proves that the error page is served as its own mark says.
/// </summary>
public sealed class BffReExecutionTests : BaseTests, IAsyncLifetime
{
    private const string FailingPath = "/api/failing";
    private const string ErrorPath = "/error";
    private const string Subject = "sub-1";

    private static DateTimeOffset Now { get; } = new(2026, 1, 2, 5, 0, 0, TimeSpan.Zero);

    private static string Handle { get; } = new('a', 43);

    private Mock<IBffSessionManager> MockManager { get; }

    private WebApplication? App { get; set; }

    public BffReExecutionTests()
    {
        MockManager = CreateStrictMock<IBffSessionManager>();
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (App is not null)
            await App.DisposeAsync();
    }

    private void SetupSession()
    {
        var metadata = new BffSessionMetadata
        {
            Frontend = BffTestFrontends.Name,
            Authority = BffTestFrontends.Authority,
            ClientId = BffTestFrontends.ClientId,
            Issuer = BffTestFrontends.Authority,
            Subject = Subject,
            CreatedAt = Now,
            LastAccessedAt = Now,
            AbsoluteExpiresAt = Now.AddHours(8),
            IdleExpiresAt = Now.AddHours(1),
        };
        var payload = new BffSessionPayload
        {
            IdToken = "id-token",
            LogoutGuard = "guard",
            Claims = [new BffStoredClaim { Type = JoseClaimNames.Payload.Sub, Value = Subject }],
        };
        MockManager
            .Setup(x => x.LoadAsync(Handle, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BffSessionState(Handle, "store-key", 1, metadata, payload))
            .Verifiable(Times.Once);
    }

    // Builds a pipeline whose API always fails and whose error page writes the subject of the user it sees. Both opt
    // out of rate limiting, so the strict gate judges nothing.
    private RequestDelegate CreatePipeline(
        Action<IApplicationBuilder> useErrorHandler,
        Action<IEndpointConventionBuilder> markErrorPage
    )
    {
        var builder = WebApplication.CreateSlimBuilder(
            new WebApplicationOptions { EnvironmentName = Environments.Production }
        );
        var serviceCollection = builder.Services;
        serviceCollection.AddSingleton<TimeProvider>(new FakeTimeProvider(Now));
        serviceCollection.AddSingleton(BffTestFrontends.CreateCatalog());
        serviceCollection.AddSingleton(MockManager.Object);
        serviceCollection.AddSingleton(CreateStrictMock<IBffAuditRecorder>().Object);
        serviceCollection.AddSingleton(CreateStrictMock<IRateLimitGate>().Object);
        serviceCollection.AddSingleton<BffCookies>();
        serviceCollection.AddSingleton<BffPageReload>();
        serviceCollection.AddSingleton<BffSessionResolver>();
        serviceCollection.AddSingleton<BffConnectionSessions>();
        serviceCollection.AddAntiforgery();
        serviceCollection
            .AddAuthentication(BffDefaults.AuthenticationScheme)
            .AddScheme<AuthenticationSchemeOptions, BffAuthenticationHandler>(
                BffDefaults.AuthenticationScheme,
                configureOptions: null
            );
        serviceCollection.AddAuthorization();

        App = builder.Build();
        IApplicationBuilder app = App;
        useErrorHandler(app);
        app.UseRouting();
        app.UseBff();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseEndpoints(endpoints =>
        {
            endpoints
                .MapGet(FailingPath, static string () => throw new TimeoutException())
                .AsBffApi()
                .RequireAuthorization()
                .WithoutRateLimiting();
            var errorPage = endpoints.MapGet(
                ErrorPath,
                static (ClaimsPrincipal user) =>
                    user.FindFirstValue(JoseClaimNames.Payload.Sub) ?? "anonymous"
            );
            markErrorPage(errorPage);
            errorPage.WithoutRateLimiting();
        });
        return app.Build();
    }

    private async ValueTask<(int StatusCode, string Body)> SendAsync(
        RequestDelegate pipeline,
        string path,
        CancellationToken cancellationToken
    )
    {
        Assert.NotNull(App);
        await using var scope = App.Services.CreateAsyncScope();
        var httpContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        httpContext.Request.Method = HttpMethods.Get;
        httpContext.Request.Scheme = "https";
        httpContext.Request.Host = new HostString("app.example.com");
        httpContext.Request.Path = path;
        httpContext.Request.Headers.Cookie = $"{BffTestFrontends.SessionCookieName}={Handle}";
        httpContext.Request.Headers[BffDefaults.AntiforgeryHeaderName] =
            BffDefaults.AntiforgeryHeaderValue;
        httpContext.Response.Body = new MemoryStream();

        await pipeline(httpContext);

        httpContext.Response.Body.Position = 0;
        using var reader = new StreamReader(httpContext.Response.Body, SecureEncoding.UTF8);
        var body = await reader.ReadToEndAsync(cancellationToken);
        return (httpContext.Response.StatusCode, body);
    }

    #region UseExceptionHandler Tests

    [Fact]
    public async Task UseExceptionHandler_WhenTheErrorPageIsMarked_ServesItToTheSignedInUser()
    {
        SetupSession();
        var pipeline = CreatePipeline(
            app => app.UseExceptionHandler(ErrorPath),
            page => page.AsBffPage().RequireAuthorization()
        );

        var (statusCode, body) = await SendAsync(pipeline, FailingPath, CancellationToken.None);

        Assert.Equal(StatusCodes.Status500InternalServerError, statusCode);
        Assert.Equal(Subject, body);
    }

    [Fact]
    public async Task UseExceptionHandler_WhenTheErrorPageIsUnmarked_ServesItWithoutTheSignedInUser()
    {
        // The cookie authenticates only a guarded endpoint, so the user of the API that failed isn't the page's.
        SetupSession();
        var pipeline = CreatePipeline(app => app.UseExceptionHandler(ErrorPath), _ => { });

        var (statusCode, body) = await SendAsync(pipeline, FailingPath, CancellationToken.None);

        Assert.Equal(StatusCodes.Status500InternalServerError, statusCode);
        Assert.Equal("anonymous", body);
    }

    #endregion

    #region UseStatusCodePagesWithReExecute Tests

    [Fact]
    public async Task UseStatusCodePagesWithReExecute_WhenNoEndpointMatched_ServesTheMarkedPageToTheSignedInUser()
    {
        // The first run authenticates nobody, since it has no endpoint that the BFF guards.
        SetupSession();
        var pipeline = CreatePipeline(
            app => app.UseStatusCodePagesWithReExecute(ErrorPath),
            page => page.AsBffPage().RequireAuthorization()
        );

        var (statusCode, body) = await SendAsync(pipeline, "/missing", CancellationToken.None);

        Assert.Equal(StatusCodes.Status404NotFound, statusCode);
        Assert.Equal(Subject, body);
    }

    #endregion
}
