// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NCode.Coordination;
using NCode.Identity.AspNetCore;
using NCode.Identity.OpenId.GlobalDirectory.Server.Entities;
using NCode.Identity.OpenId.GlobalDirectory.Server.RateLimiting;
using NCode.Identity.RateLimiting;
using NCode.Identity.RateLimiting.Options;
using NCode.Identity.Secrets.Persistence;
using Xunit;

namespace NCode.Identity.OpenId.GlobalDirectory.Server;

/// <summary>
/// Drives the directory API past its <c>directory_address</c> and <c>directory_client</c> limits through a host that
/// maps it, and confirms that a refused request is answered <c>429 Too Many Requests</c> with <c>Retry-After</c> and
/// <c>Cache-Control: no-store</c>, that a request under the limit is answered as without one, that a request without a
/// remote address is not counted by address, and that an unavailable counter store admits every request.
/// </summary>
// See ADR-1246.
public sealed class DirectoryRateLimitTests : IAsyncLifetime
{
    /// <summary>
    /// The header a test sends the request's remote address in, which the host sets before the directory's gates run.
    /// </summary>
    private const string RemoteAddressHeader = "X-Test-Remote-Address";

    /// <summary>
    /// The remote address the over-limit requests come from.
    /// </summary>
    private const string RemoteAddress = "203.0.113.7";

    /// <summary>
    /// The remote address the requests under the limit come from.
    /// </summary>
    private const string OtherRemoteAddress = "203.0.113.8";

    /// <summary>
    /// The path of the directory's token route.
    /// </summary>
    private const string TokenPath = "/directory/v1/token";

    /// <summary>
    /// The path of an authenticated directory route: the placement of a tenant no cell holds.
    /// </summary>
    private const string TenantPath = "/directory/v1/tenants/acme";

    /// <summary>
    /// The control-plane cell the directory's configuration names.
    /// </summary>
    private const string ControlPlaneCell = "control";

    /// <summary>
    /// The limit each test sets on the limit it drives.
    /// </summary>
    private const int Limit = 2;

    /// <summary>
    /// Gets the in-memory database connection of the directory's store.
    /// </summary>
    private SqliteConnection Connection { get; } = new("DataSource=:memory:");

    /// <summary>
    /// Gets or sets the host of the test, once it has started.
    /// </summary>
    private WebApplication? AppOrNull { get; set; }

    /// <summary>
    /// Gets the host of the test.
    /// </summary>
    private WebApplication App => AppOrNull ?? throw new InvalidOperationException();

    /// <inheritdoc />
    public Task InitializeAsync()
    {
        Connection.Open();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        if (AppOrNull is not null)
            await AppOrNull.DisposeAsync();

        await Connection.DisposeAsync();
    }

    #region Helpers

    /// <summary>
    /// Starts a host that maps the directory API with one rate limit set, and sets each request's remote address from
    /// <see cref="RemoteAddressHeader"/>, since the test server gives a request none.
    /// </summary>
    /// <param name="limitName">The name of the limit to set.</param>
    /// <param name="counterService">The counter service to count in, or <see langword="null"/> for the in-process
    /// coordination provider's.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes once the host has started.</returns>
    private async ValueTask StartAsync(
        string limitName,
        ICounterService? counterService,
        CancellationToken cancellationToken
    )
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(
            DirectoryServerTestOptions.Create(
                ControlPlaneCell,
                "root",
                "https://control-plane.example"
            )
        );
        builder.Services.AddDbContextFactory<DirectoryDbContext>(options =>
            options.UseSqlite(Connection)
        );
        var libraries = DirectoryServerTestOptions.AddDirectoryTokenServices(builder.Services);
        builder.Services.AddSingleton<
            IPublicJwksReader,
            DirectoryServerTestOptions.AcceptingPublicJwksReader
        >();
        libraries.AddOpenIdDirectoryServer(
            builder.Configuration,
            builder.Services.AddRateLimitingServices()
        );
        builder.Services.Configure<RateLimitingOptions>(options =>
            options.Limits[limitName] = Limit
        );
        if (counterService is not null)
            builder.Services.Replace(ServiceDescriptor.Singleton(counterService));

        var app = builder.Build();
        app.Use(
            (context, next) =>
            {
                if (
                    context.Request.Headers.TryGetValue(RemoteAddressHeader, out var value)
                    && IPAddress.TryParse(value.ToString(), out var address)
                )
                    context.Connection.RemoteIpAddress = address;

                return next(context);
            }
        );
        app.MapDirectory();

        var dbContextFactory = app.Services.GetRequiredService<
            IDbContextFactory<DirectoryDbContext>
        >();
        await using (var dbContext = await dbContextFactory.CreateDbContextAsync(cancellationToken))
        {
            await dbContext.Database.EnsureCreatedAsync(cancellationToken);
            dbContext.Cells.Add(
                new CellRecord
                {
                    Name = ControlPlaneCell,
                    Region = "region-a",
                    Kind = CellKinds.Shared,
                    IsControlPlane = true,
                    ClientJwksJson = """{"keys":[]}""",
                }
            );
            await dbContext.SaveChangesAsync(cancellationToken);
        }

        await app.StartAsync(cancellationToken);
        AppOrNull = app;
    }

    /// <summary>
    /// Sends a token request without a client assertion, which the token route refuses <c>400 Bad Request</c> once the
    /// rate limits admit it.
    /// </summary>
    /// <param name="remoteAddress">The remote address the request comes from, or <see langword="null"/> for
    /// none.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The response.</returns>
    private async ValueTask<HttpResponseMessage> PostTokenAsync(
        string? remoteAddress,
        CancellationToken cancellationToken
    )
    {
        using var client = App.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, TokenPath);
        request.Content = new FormUrlEncodedContent(
            new Dictionary<string, string> { ["grant_type"] = "client_credentials" }
        );
        if (remoteAddress is not null)
            request.Headers.Add(RemoteAddressHeader, remoteAddress);

        return await client.SendAsync(request, cancellationToken);
    }

    /// <summary>
    /// Sends a request for a tenant's placement with an access token of a cell's client, from no remote address.
    /// </summary>
    /// <param name="cell">The name of the cell whose client sends the request.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The response.</returns>
    private async ValueTask<HttpResponseMessage> GetTenantAsync(
        string cell,
        CancellationToken cancellationToken
    )
    {
        var token = await DirectoryServerTestOptions.CreateTokenAsync(
            App.Services,
            GlobalDirectoryProtocol.CellClientIdPrefix + cell,
            cancellationToken: cancellationToken
        );
        using var client = App.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, TenantPath);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request, cancellationToken);
    }

    /// <summary>
    /// Asserts that a response is the directory's refusal of a request over a rate limit.
    /// </summary>
    /// <param name="response">The response to check.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes once the body is read.</returns>
    private static async ValueTask AssertTooManyRequestsAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken
    )
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.TooManyRequests, body);
        var retryAfter = response.Headers.RetryAfter?.Delta;
        Assert.NotNull(retryAfter);
        Assert.InRange(retryAfter.Value, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(120));
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var document = JsonElement.Parse(body);
        Assert.Equal(429, document.GetProperty("status").GetInt32());
        Assert.Equal("Too Many Requests", document.GetProperty("title").GetString());
        Assert.Equal(DirectoryRateLimitRefusal.Detail, document.GetProperty("detail").GetString());
        var retryAfterSeconds = document.GetProperty(RetryAfterProblem.MemberName).GetInt64();
        Assert.Equal((long)retryAfter.Value.TotalSeconds, retryAfterSeconds);
    }

    #endregion

    #region Address Limit Tests

    [Fact]
    public async Task PostToken_WhenAnAddressIsOverTheAddressLimit_IsRefusedWithRetryAfterAndNoStore()
    {
        await StartAsync(DirectoryRateLimits.Address, null, CancellationToken.None);

        // The third request is over the limit whether or not the minute rolls over between the requests: the previous
        // window's count weighs almost fully at the start of the next one.
        for (var i = 0; i < Limit; ++i)
        {
            using var admitted = await PostTokenAsync(RemoteAddress, CancellationToken.None);
            Assert.Equal(HttpStatusCode.BadRequest, admitted.StatusCode);
        }

        using var refused = await PostTokenAsync(RemoteAddress, CancellationToken.None);

        await AssertTooManyRequestsAsync(refused, CancellationToken.None);
    }

    [Fact]
    public async Task PostToken_WhenAnotherAddressIsOverTheAddressLimit_IsAnsweredAsWithoutTheLimit()
    {
        await StartAsync(DirectoryRateLimits.Address, null, CancellationToken.None);
        for (var i = 0; i <= Limit; ++i)
        {
            using var flood = await PostTokenAsync(RemoteAddress, CancellationToken.None);
        }

        using var response = await PostTokenAsync(OtherRemoteAddress, CancellationToken.None);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task PostToken_WhenTheRequestsHaveNoRemoteAddress_LeavesThemUncountedByTheAddressLimit()
    {
        await StartAsync(DirectoryRateLimits.Address, null, CancellationToken.None);
        for (var i = 0; i < Limit; ++i)
        {
            using var admitted = await PostTokenAsync(null, CancellationToken.None);
        }

        using var response = await PostTokenAsync(null, CancellationToken.None);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    #endregion

    #region Client Limit Tests

    [Fact]
    public async Task GetTenant_WhenAClientIsOverTheClientLimit_IsRefusedWithRetryAfterAndNoStore()
    {
        await StartAsync(DirectoryRateLimits.Client, null, CancellationToken.None);
        for (var i = 0; i < Limit; ++i)
        {
            using var admitted = await GetTenantAsync(ControlPlaneCell, CancellationToken.None);
            Assert.Equal(HttpStatusCode.NotFound, admitted.StatusCode);
        }

        using var refused = await GetTenantAsync(ControlPlaneCell, CancellationToken.None);

        await AssertTooManyRequestsAsync(refused, CancellationToken.None);
    }

    [Fact]
    public async Task GetTenant_WhenAnotherClientIsOverTheClientLimit_IsAnsweredAsWithoutTheLimit()
    {
        await StartAsync(DirectoryRateLimits.Client, null, CancellationToken.None);
        for (var i = 0; i <= Limit; ++i)
        {
            using var flood = await GetTenantAsync(ControlPlaneCell, CancellationToken.None);
        }

        using var response = await GetTenantAsync("a", CancellationToken.None);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    #endregion

    #region Counter Store Failure Tests

    [Fact]
    public async Task GetTenant_WhenTheCounterStoreIsUnavailable_AdmitsEveryRequestUncounted()
    {
        await StartAsync(
            DirectoryRateLimits.Client,
            new UnavailableCounterService(),
            CancellationToken.None
        );
        for (var i = 0; i < Limit; ++i)
        {
            using var admitted = await GetTenantAsync(ControlPlaneCell, CancellationToken.None);
        }

        // The limits protect capacity and fail open, as ADR-1246 decides: an outage of the counter store admits the
        // directory's requests rather than refusing every cell.
        using var response = await GetTenantAsync(ControlPlaneCell, CancellationToken.None);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    #endregion
}
