// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NCode.Coordination;
using NCode.Identity.AspNetCore;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using NCode.Identity.OpenId.Setup;
using NCode.Identity.OpenId.Setup.Contracts;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Endpoints;

/// <summary>
/// Drives the setup surface past its <c>setup_attempts</c> limit through the real host, and confirms that a refused
/// attempt is answered <c>429 Too Many Requests</c> with <c>Retry-After</c> and the wizard's problem document, that the
/// token checks and root creations of one address count together in a fixed minute, that another address and the next
/// minute are admitted, that the attempts without a remote address count together, that replicas sharing the
/// coordination counters share the count, that the pages and a surface that is not served are not counted, and that an
/// unavailable counter store admits every attempt uncounted.
/// </summary>
// See ADR-1246 and ADR-1512.
public sealed class SetupRateLimitTests
{
    private const string SetupToken = "integration-test-setup-token-0123456789";

    private const string WrongToken = "integration-test-wrong-token-0123456789";

    private const string TokenPath = "/setup/api/token";

    private const string RootPath = "/setup/api/root";

    private const string StatusPath = "/setup/api/status";

    private const string RemoteAddress = "203.0.113.9";

    private const string OtherRemoteAddress = "203.0.113.10";

    #region Helpers

    /// <summary>
    /// Creates a client that calls the host over HTTPS, the only transport the setup surface is served over.
    /// </summary>
    /// <param name="factory">The host the client calls.</param>
    /// <returns>The client.</returns>
    private static HttpClient CreateClient(HostApplicationFactory factory) =>
        factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
            }
        );

    /// <summary>
    /// Sends a token check from a remote address, or without one.
    /// </summary>
    /// <param name="client">The client of the host that receives the request.</param>
    /// <param name="token">The setup token the request carries.</param>
    /// <param name="remoteAddress">The remote address the request comes from, or <see langword="null"/> for a request
    /// without a remote address.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The response.</returns>
    private static async ValueTask<HttpResponseMessage> PostTokenAsync(
        HttpClient client,
        string token,
        string? remoteAddress,
        CancellationToken cancellationToken
    )
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, TokenPath);
        if (remoteAddress is not null)
            request.Headers.Add(TestRemoteAddressStartupFilter.HeaderName, remoteAddress);
        request.Content = JsonContent.Create(new CheckSetupTokenRequest { Token = token });
        return await client.SendAsync(request, cancellationToken);
    }

    /// <summary>
    /// Sends a root creation from a remote address.
    /// </summary>
    /// <param name="client">The client of the host that receives the request.</param>
    /// <param name="token">The setup token the request carries.</param>
    /// <param name="remoteAddress">The remote address the request comes from.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The response.</returns>
    private static async ValueTask<HttpResponseMessage> PostRootAsync(
        HttpClient client,
        string token,
        string remoteAddress,
        CancellationToken cancellationToken
    )
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, RootPath);
        request.Headers.Add(TestRemoteAddressStartupFilter.HeaderName, remoteAddress);
        request.Content = JsonContent.Create(
            new CreateRootRequest
            {
                Token = token,
                UserName = "root-admin",
                Email = "root-admin@example.test",
                Password = "root-admin-password-0123",
            }
        );
        return await client.SendAsync(request, cancellationToken);
    }

    /// <summary>
    /// Reads the setup status from a remote address.
    /// </summary>
    /// <param name="client">The client of the host that receives the request.</param>
    /// <param name="remoteAddress">The remote address the request comes from.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The response.</returns>
    private static async ValueTask<HttpResponseMessage> GetStatusAsync(
        HttpClient client,
        string remoteAddress,
        CancellationToken cancellationToken
    )
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, StatusPath);
        request.Headers.Add(TestRemoteAddressStartupFilter.HeaderName, remoteAddress);
        return await client.SendAsync(request, cancellationToken);
    }

    /// <summary>
    /// Asserts that a response is the setup surface's refusal of an attempt over its limit: <c>429</c> with
    /// <c>Retry-After</c> and <c>Cache-Control: no-store</c>, and a problem document whose detail and
    /// <c>retryAfterSeconds</c> member state the same wait.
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
        Assert.InRange(retryAfter.Value, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(60));
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var seconds = (long)retryAfter.Value.TotalSeconds;
        var document = JsonElement.Parse(body);
        Assert.Equal(429, document.GetProperty("status").GetInt32());
        Assert.Equal("Too Many Requests", document.GetProperty("title").GetString());
        var expectedDetail =
            seconds == 1
                ? "Too many setup attempts. Try again in 1 second."
                : string.Create(
                    CultureInfo.InvariantCulture,
                    $"Too many setup attempts. Try again in {seconds} seconds."
                );
        Assert.Equal(expectedDetail, document.GetProperty("detail").GetString());
        Assert.Equal(seconds, document.GetProperty(RetryAfterProblem.MemberName).GetInt64());
    }

    #endregion

    #region Attempt Limit Tests

    [Fact]
    public async Task PostTokenAndPostRoot_WhenAnAddressIsOverItsLimit_AreRefusedTogether()
    {
        await using var factory = new LimitedSetupApplicationFactory(
            limit: 2,
            SharedCounters.Create(),
            new ShiftedTimeProvider()
        );
        using var client = CreateClient(factory);

        // A token check and a root creation with a wrong token count as one attempt each.
        using var check = await PostTokenAsync(
            client,
            WrongToken,
            RemoteAddress,
            CancellationToken.None
        );
        using var create = await PostRootAsync(
            client,
            WrongToken,
            RemoteAddress,
            CancellationToken.None
        );
        using var refusedCheck = await PostTokenAsync(
            client,
            SetupToken,
            RemoteAddress,
            CancellationToken.None
        );
        using var refusedCreate = await PostRootAsync(
            client,
            SetupToken,
            RemoteAddress,
            CancellationToken.None
        );

        Assert.Equal(HttpStatusCode.Forbidden, check.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
        await AssertTooManyRequestsAsync(refusedCheck, CancellationToken.None);
        await AssertTooManyRequestsAsync(refusedCreate, CancellationToken.None);
    }

    [Fact]
    public async Task PostToken_WhenAnotherAddressIsOverItsLimit_IsAdmitted()
    {
        await using var factory = new LimitedSetupApplicationFactory(
            limit: 1,
            SharedCounters.Create(),
            new ShiftedTimeProvider()
        );
        using var client = CreateClient(factory);
        using var admitted = await PostTokenAsync(
            client,
            WrongToken,
            RemoteAddress,
            CancellationToken.None
        );
        using var refused = await PostTokenAsync(
            client,
            WrongToken,
            RemoteAddress,
            CancellationToken.None
        );

        using var otherAddress = await PostTokenAsync(
            client,
            WrongToken,
            OtherRemoteAddress,
            CancellationToken.None
        );

        Assert.Equal(HttpStatusCode.Forbidden, admitted.StatusCode);
        await AssertTooManyRequestsAsync(refused, CancellationToken.None);
        Assert.Equal(HttpStatusCode.Forbidden, otherAddress.StatusCode);
    }

    [Fact]
    public async Task PostToken_WhenTheNextMinuteStarts_AdmitsTheAddressThatWasOverItsLimit()
    {
        var clock = new ShiftedTimeProvider();
        await using var factory = new LimitedSetupApplicationFactory(
            limit: 1,
            SharedCounters.Create(),
            clock
        );
        using var client = CreateClient(factory);
        using var admitted = await PostTokenAsync(
            client,
            WrongToken,
            RemoteAddress,
            CancellationToken.None
        );
        using var refused = await PostTokenAsync(
            client,
            WrongToken,
            RemoteAddress,
            CancellationToken.None
        );
        clock.Shift(TimeSpan.FromMinutes(1));

        using var nextMinute = await PostTokenAsync(
            client,
            WrongToken,
            RemoteAddress,
            CancellationToken.None
        );

        Assert.Equal(HttpStatusCode.Forbidden, admitted.StatusCode);
        await AssertTooManyRequestsAsync(refused, CancellationToken.None);
        Assert.Equal(HttpStatusCode.Forbidden, nextMinute.StatusCode);
    }

    [Fact]
    public async Task PostToken_WhenTheRequestsHaveNoRemoteAddress_CountsTheirAttemptsTogether()
    {
        await using var factory = new LimitedSetupApplicationFactory(
            limit: 1,
            SharedCounters.Create(),
            new ShiftedTimeProvider()
        );
        using var client = CreateClient(factory);
        using var admitted = await PostTokenAsync(
            client,
            WrongToken,
            remoteAddress: null,
            CancellationToken.None
        );

        using var refused = await PostTokenAsync(
            client,
            WrongToken,
            remoteAddress: null,
            CancellationToken.None
        );

        Assert.Equal(HttpStatusCode.Forbidden, admitted.StatusCode);
        await AssertTooManyRequestsAsync(refused, CancellationToken.None);
    }

    [Fact]
    public async Task PostToken_WhenTheHostSetsNoLimit_AdmitsTenAttemptsAMinuteFromOneAddress()
    {
        await using var factory = new LimitedSetupApplicationFactory(
            limit: null,
            SharedCounters.Create(),
            new ShiftedTimeProvider()
        );
        using var client = CreateClient(factory);

        for (var i = 0; i < SetupDefaults.SetupAttemptsPerMinute; ++i)
        {
            using var admitted = await PostTokenAsync(
                client,
                WrongToken,
                RemoteAddress,
                CancellationToken.None
            );
            Assert.Equal(HttpStatusCode.Forbidden, admitted.StatusCode);
        }

        using var refused = await PostTokenAsync(
            client,
            WrongToken,
            RemoteAddress,
            CancellationToken.None
        );

        await AssertTooManyRequestsAsync(refused, CancellationToken.None);
    }

    [Fact]
    public async Task PostToken_WhenASecondReplicaSharesTheCounters_RefusesTheAddressOverTheLimitAcrossBoth()
    {
        var counters = SharedCounters.Create();
        var clock = new ShiftedTimeProvider();
        await using var first = new LimitedSetupApplicationFactory(limit: 2, counters, clock);
        await using var second = new LimitedSetupApplicationFactory(limit: 2, counters, clock);
        using var firstClient = CreateClient(first);
        using var secondClient = CreateClient(second);

        for (var i = 0; i < 2; ++i)
        {
            using var admitted = await PostTokenAsync(
                firstClient,
                WrongToken,
                RemoteAddress,
                CancellationToken.None
            );
            Assert.Equal(HttpStatusCode.Forbidden, admitted.StatusCode);
        }

        using var refused = await PostTokenAsync(
            secondClient,
            WrongToken,
            RemoteAddress,
            CancellationToken.None
        );

        await AssertTooManyRequestsAsync(refused, CancellationToken.None);
    }

    #endregion

    #region Uncounted Request Tests

    [Fact]
    public async Task GetStatus_WhenAnAddressIsOverItsLimit_IsStillAnswered()
    {
        await using var factory = new LimitedSetupApplicationFactory(
            limit: 1,
            SharedCounters.Create(),
            new ShiftedTimeProvider()
        );
        using var client = CreateClient(factory);
        using var admitted = await PostTokenAsync(
            client,
            WrongToken,
            RemoteAddress,
            CancellationToken.None
        );
        using var refused = await PostTokenAsync(
            client,
            WrongToken,
            RemoteAddress,
            CancellationToken.None
        );

        using var status = await GetStatusAsync(client, RemoteAddress, CancellationToken.None);

        Assert.Equal(HttpStatusCode.Forbidden, admitted.StatusCode);
        await AssertTooManyRequestsAsync(refused, CancellationToken.None);
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
    }

    [Fact]
    public async Task PostToken_WhenTheInstanceIsInitialized_AnswersNotFoundUncountedWhateverTheLimit()
    {
        await using var factory = new LimitedSetupApplicationFactory(
            limit: 1,
            SharedCounters.Create(),
            new ShiftedTimeProvider()
        );
        using var client = CreateClient(factory);
        using var created = await PostRootAsync(
            client,
            SetupToken,
            RemoteAddress,
            CancellationToken.None
        );

        // The root creation spent the address's one attempt, yet the surface no longer exists, so no attempt is counted
        // and none is refused.
        using var first = await PostTokenAsync(
            client,
            WrongToken,
            RemoteAddress,
            CancellationToken.None
        );
        using var second = await PostTokenAsync(
            client,
            WrongToken,
            RemoteAddress,
            CancellationToken.None
        );

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, first.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, second.StatusCode);
    }

    #endregion

    #region Counter Store Failure Tests

    [Fact]
    public async Task PostToken_WhenTheCounterStoreIsUnavailable_AdmitsEveryAttemptUncounted()
    {
        await using var factory = new LimitedSetupApplicationFactory(
            limit: 1,
            new UnavailableCounterService(),
            new ShiftedTimeProvider()
        );
        using var client = CreateClient(factory);
        using var first = await PostTokenAsync(
            client,
            WrongToken,
            RemoteAddress,
            CancellationToken.None
        );
        using var second = await PostTokenAsync(
            client,
            WrongToken,
            RemoteAddress,
            CancellationToken.None
        );

        // The limit protects capacity and fails open, as ADR-1246 decides: the setup token it guards is at least 32
        // characters or 256 random bits, so a store outage admits the attempts rather than refusing every one.
        using var third = await PostTokenAsync(
            client,
            WrongToken,
            RemoteAddress,
            CancellationToken.None
        );

        Assert.Equal(HttpStatusCode.Forbidden, first.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, second.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, third.StatusCode);
    }

    #endregion

    /// <summary>
    /// A host whose setup token is configured, whose <c>setup_attempts</c> limit is set in <c>RateLimiting:Limits</c>
    /// when the test gives one, whose rate limits count in a counter service other hosts may share and on a clock the
    /// test moves, and whose requests take their remote address from the test's header.
    /// </summary>
    /// <param name="limit">The limit to set, or <see langword="null"/> for the default.</param>
    /// <param name="counters">The counter service the limits count in.</param>
    /// <param name="clock">The clock of the host.</param>
    private sealed class LimitedSetupApplicationFactory(
        int? limit,
        ICounterService counters,
        TimeProvider clock
    ) : HostApplicationFactory
    {
        /// <inheritdoc />
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);

            var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                [$"{SetupOptions.SectionName}:Token"] = SetupToken,
            };
            if (limit is { } value)
            {
                settings["RateLimiting:Limits:setup_attempts"] = value.ToString(
                    CultureInfo.InvariantCulture
                );
            }

            builder.ConfigureAppConfiguration(configurationBuilder =>
                configurationBuilder.AddInMemoryCollection(settings)
            );
            builder.ConfigureTestServices(serviceCollection =>
            {
                serviceCollection.AddSingleton(counters);
                serviceCollection.AddSingleton(clock);
                serviceCollection.AddSingleton<IStartupFilter, TestRemoteAddressStartupFilter>();
            });
        }
    }
}
