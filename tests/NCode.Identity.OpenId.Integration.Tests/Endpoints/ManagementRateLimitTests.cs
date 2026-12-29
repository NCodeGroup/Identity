// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NCode.Coordination;
using NCode.Identity.AspNetCore;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Endpoints;

/// <summary>
/// Drives the management API past its <c>api_address</c> and <c>api_principal</c> limits through the real host, and
/// confirms the refused request is answered <c>429 Too Many Requests</c> with <c>Retry-After</c> before the caller is
/// authenticated, that the next window admits, and that replicas sharing the coordination counters share the count.
/// </summary>
// See ADR-1246.
public sealed class ManagementRateLimitTests
{
    private const string CallerPath = "/api/me";

    private const string RemoteAddress = "203.0.113.7";

    private const string OtherRemoteAddress = "203.0.113.8";

    #region Helpers

    /// <summary>
    /// Creates the counter service of one in-process coordination provider, which several hosts share as the nodes of
    /// one cluster.
    /// </summary>
    /// <returns>The shared counter service.</returns>
    private static ICounterService CreateSharedCounters()
    {
        var serviceCollection = new ServiceCollection();
        var binding = new ProviderBinding(InProcessCoordinationBuilderExtensions.ProviderName);
        serviceCollection.AddLogging();
        serviceCollection.AddMetrics();
        serviceCollection.AddCoordination(builder =>
            builder.AddInProcessProvider().UseSingleNode().Bind(binding)
        );
        var serviceProvider = serviceCollection.BuildServiceProvider();
        return serviceProvider.GetRequiredService<ICounterService>();
    }

    /// <summary>
    /// Sends an unauthenticated request to the caller route from a remote address.
    /// </summary>
    /// <param name="client">The client of the host that receives the request.</param>
    /// <param name="remoteAddress">The remote address the request comes from.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The response.</returns>
    private static async ValueTask<HttpResponseMessage> GetCallerAsync(
        HttpClient client,
        string remoteAddress,
        CancellationToken cancellationToken
    )
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, CallerPath);
        request.Headers.Add(TestRemoteAddressStartupFilter.HeaderName, remoteAddress);
        return await client.SendAsync(request, cancellationToken);
    }

    /// <summary>
    /// Asserts that a response is the management API's refusal of a request over a rate limit.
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
        var retryAfterSeconds = document.GetProperty(RetryAfterProblem.MemberName).GetInt64();
        Assert.Equal((long)retryAfter.Value.TotalSeconds, retryAfterSeconds);
    }

    #endregion

    #region Address Limit Tests

    [Fact]
    public async Task GetCaller_WhenAnAddressIsOverItsLimit_IsRefusedBeforeAuthenticationUntilTheNextWindow()
    {
        var clock = new ShiftedTimeProvider();
        await using var factory = new LimitedApplicationFactory(
            ManagementRateLimitNames.Address,
            limit: 2,
            CreateSharedCounters(),
            clock
        );
        using var client = factory.CreateClient();

        // The third request is over the limit whether or not the minute rolls over between the requests: the previous
        // window's count weighs almost fully at the start of the next one. An admitted request without a token is
        // answered 401 by the caller gate, which a refused request never reaches.
        for (var i = 0; i < 2; ++i)
        {
            using var admitted = await GetCallerAsync(
                client,
                RemoteAddress,
                CancellationToken.None
            );
            Assert.Equal(HttpStatusCode.Unauthorized, admitted.StatusCode);
        }

        using var refused = await GetCallerAsync(client, RemoteAddress, CancellationToken.None);
        using var otherAddress = await GetCallerAsync(
            client,
            OtherRemoteAddress,
            CancellationToken.None
        );
        clock.Shift(TimeSpan.FromMinutes(2));
        using var nextWindow = await GetCallerAsync(client, RemoteAddress, CancellationToken.None);

        await AssertTooManyRequestsAsync(refused, CancellationToken.None);
        Assert.Equal(HttpStatusCode.Unauthorized, otherAddress.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, nextWindow.StatusCode);
    }

    [Fact]
    public async Task GetCaller_WhenASecondReplicaSharesTheCounters_RefusesTheAddressOverTheLimitAcrossBoth()
    {
        var counters = CreateSharedCounters();
        var clock = new ShiftedTimeProvider();
        await using var first = new LimitedApplicationFactory(
            ManagementRateLimitNames.Address,
            limit: 2,
            counters,
            clock
        );
        await using var second = new LimitedApplicationFactory(
            ManagementRateLimitNames.Address,
            limit: 2,
            counters,
            clock
        );
        using var firstClient = first.CreateClient();
        using var secondClient = second.CreateClient();

        for (var i = 0; i < 2; ++i)
        {
            using var admitted = await GetCallerAsync(
                firstClient,
                RemoteAddress,
                CancellationToken.None
            );
            Assert.Equal(HttpStatusCode.Unauthorized, admitted.StatusCode);
        }

        using var refused = await GetCallerAsync(
            secondClient,
            RemoteAddress,
            CancellationToken.None
        );

        await AssertTooManyRequestsAsync(refused, CancellationToken.None);
    }

    #endregion

    #region Principal Limit Tests

    [Fact]
    public async Task GetCaller_WhenTheCallerIsOverItsLimit_ReturnsTooManyRequests()
    {
        await using var factory = new LimitedApplicationFactory(
            ManagementRateLimitNames.Principal,
            limit: 2,
            CreateSharedCounters(),
            new ShiftedTimeProvider()
        );
        using var client = await factory.CreateAdministratorClientAsync(CancellationToken.None);

        for (var i = 0; i < 2; ++i)
        {
            using var admitted = await client.GetAsync(CallerPath, CancellationToken.None);
            Assert.Equal(HttpStatusCode.OK, admitted.StatusCode);
        }

        using var refused = await client.GetAsync(CallerPath, CancellationToken.None);

        await AssertTooManyRequestsAsync(refused, CancellationToken.None);
    }

    #endregion

    /// <summary>
    /// The names of the management API's rate limits, as an operator names them in <c>RateLimiting:Limits</c>.
    /// </summary>
    private static class ManagementRateLimitNames
    {
        /// <summary>
        /// The per-minute limit of one remote address.
        /// </summary>
        public const string Address = "api_address";

        /// <summary>
        /// The per-minute limit of one authenticated management caller.
        /// </summary>
        public const string Principal = "api_principal";
    }

    /// <summary>
    /// A clock that reads the system's time shifted by an offset a test moves forward, so a test reaches the next rate
    /// limit window without waiting for it.
    /// </summary>
    private sealed class ShiftedTimeProvider : TimeProvider
    {
        /// <summary>
        /// Gets the offset added to the system's time.
        /// </summary>
        private TimeSpan Offset { get; set; }

        /// <summary>
        /// Moves the clock forward.
        /// </summary>
        /// <param name="offset">How far to move it.</param>
        public void Shift(TimeSpan offset) => Offset += offset;

        /// <inheritdoc />
        public override DateTimeOffset GetUtcNow() => System.GetUtcNow() + Offset;
    }

    /// <summary>
    /// A host with the bootstrap administrator whose management rate limit of one name is set in
    /// <c>RateLimiting:Limits</c>, whose rate limits count in a counter service other hosts may share and on a clock
    /// the test moves, and whose requests take their remote address from the test's header.
    /// </summary>
    /// <param name="limitName">The name of the limit to set.</param>
    /// <param name="limit">The limit.</param>
    /// <param name="counters">The counter service the limits count in.</param>
    /// <param name="clock">The clock of the host.</param>
    private sealed class LimitedApplicationFactory(
        string limitName,
        int limit,
        ICounterService counters,
        TimeProvider clock
    )
        : BootstrapAdminApplicationFactory(
            new Dictionary<string, string?>
            {
                [$"RateLimiting:Limits:{limitName}"] = limit.ToString(CultureInfo.InvariantCulture),
            }
        )
    {
        /// <inheritdoc />
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);

            builder.ConfigureTestServices(serviceCollection =>
            {
                serviceCollection.AddSingleton(counters);
                serviceCollection.AddSingleton(clock);
                serviceCollection.AddSingleton<IStartupFilter, TestRemoteAddressStartupFilter>();
            });
        }
    }
}
