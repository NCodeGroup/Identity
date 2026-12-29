// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.AspNetCore;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using NCode.Identity.OpenId.Settings;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Endpoints;

/// <summary>
/// Drives the interactive sign-in surface past its tenant's <c>rate_limit_address_per_minute</c> and
/// <c>rate_limit_tenant_per_minute</c> limits through the real host, and confirms a refused page navigation is answered
/// with the refusal page and any other refused request with the gate's problem document, both <c>429 Too Many
/// Requests</c> with <c>Retry-After</c> and <c>Cache-Control: no-store</c>, and that the surface's requests and the
/// protocol endpoints' count in the same tenant counters.
/// </summary>
// See ADR-1246 and ADR-1256.
public sealed class InteractiveRateLimitTests
{
    private const string LoginPath = "/account/login";
    private const string LoginPagePath = "/account/login?ReturnUrl=%2Ffoo";
    private const string DiscoveryPath = "/.well-known/openid-configuration";
    private const string RemoteAddress = "203.0.113.7";
    private const string OtherRemoteAddress = "203.0.113.8";
    private const string SecFetchModeHeaderName = "Sec-Fetch-Mode";

    private const string RefusalMessage =
        "Too many requests have come in. Wait a minute, then try again.";

    #region Helpers

    /// <summary>
    /// Creates a host whose static tenant sets one rate-limit setting, and whose requests take their remote address
    /// from the test header.
    /// </summary>
    /// <param name="settingName">The name of the tenant's rate-limit setting.</param>
    /// <param name="limit">The limit the setting sets.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The host, which the caller disposes.</returns>
    private static async ValueTask<RemoteAddressApplicationFactory> CreateFactoryAsync(
        string settingName,
        int limit,
        CancellationToken cancellationToken
    )
    {
        var factory = new RemoteAddressApplicationFactory();
        // The tenant reads its settings at its first request, so the setting is seeded before any request.
        await factory.SeedTenantSettingsAsync(
            new Dictionary<string, object> { [settingName] = limit },
            cancellationToken
        );
        return factory;
    }

    /// <summary>
    /// Creates a client that neither follows redirects nor keeps cookies, so each request carries what the test sends.
    /// </summary>
    /// <param name="factory">The host.</param>
    /// <returns>The client.</returns>
    private static HttpClient CreateClient(HostApplicationFactory factory) =>
        factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = false,
            }
        );

    /// <summary>
    /// Posts a sign-in attempt with a wrong password from a remote address the way a browser does, through
    /// <see cref="InteractiveLogin"/>: the login page, which gives the antiforgery token, and the post, two requests
    /// that each count in the address's and the tenant's limits.
    /// </summary>
    /// <param name="client">The client of the host.</param>
    /// <param name="remoteAddress">The remote address both requests come from.</param>
    /// <param name="fetchMode">The <c>Sec-Fetch-Mode</c> both requests carry, or <see langword="null"/> for
    /// none.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The response of the post, which the caller disposes.</returns>
    private static ValueTask<HttpResponseMessage> PostSignInAttemptAsync(
        HttpClient client,
        string remoteAddress,
        string? fetchMode,
        CancellationToken cancellationToken
    )
    {
        var headers = new Dictionary<string, string>
        {
            [TestRemoteAddressStartupFilter.HeaderName] = remoteAddress,
        };
        if (fetchMode is not null)
            headers[SecFetchModeHeaderName] = fetchMode;

        var fields = new Dictionary<string, string>
        {
            ["username"] = "rate-limited-user",
            ["password"] = "wrong-password",
            ["ReturnUrl"] = "/foo",
        };
        return InteractiveLogin.PostFormAsync(
            client,
            LoginPagePath,
            LoginPath,
            sessionCookie: null,
            fields,
            headers,
            cancellationToken
        );
    }

    /// <summary>
    /// Spends two of an address's limit of three with an admitted sign-in attempt, the login page and its post, which
    /// is redirected back to the login page with its error, so the next attempt's page is admitted and its post is the
    /// first request over the limit.
    /// </summary>
    /// <param name="client">The client of the host.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes once the attempt is admitted.</returns>
    private static async ValueTask SpendTwoOfTheAddressLimitAsync(
        HttpClient client,
        CancellationToken cancellationToken
    )
    {
        using var admitted = await PostSignInAttemptAsync(
            client,
            RemoteAddress,
            fetchMode: "navigate",
            cancellationToken
        );
        Assert.Equal(HttpStatusCode.Found, admitted.StatusCode);
    }

    /// <summary>
    /// Spends the whole of an address's limit of three: an admitted sign-in attempt, then an attempt whose page is
    /// admitted and whose post is refused.
    /// </summary>
    /// <param name="client">The client of the host.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes once the address is over its limit.</returns>
    private static async ValueTask SpendTheAddressLimitAsync(
        HttpClient client,
        CancellationToken cancellationToken
    )
    {
        await SpendTwoOfTheAddressLimitAsync(client, cancellationToken);
        using var refused = await PostSignInAttemptAsync(
            client,
            RemoteAddress,
            fetchMode: "navigate",
            cancellationToken
        );
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
    }

    /// <summary>
    /// Asserts the headers every refusal carries: <c>429</c>, a <c>Retry-After</c> of at least one second and at most
    /// two windows, and <c>Cache-Control: no-store</c>.
    /// </summary>
    /// <param name="response">The refused response.</param>
    /// <param name="body">The response's body, shown when the status differs.</param>
    /// <returns>The <c>Retry-After</c> the response carries.</returns>
    private static TimeSpan AssertRefusalHeaders(HttpResponseMessage response, string body)
    {
        Assert.True(response.StatusCode == HttpStatusCode.TooManyRequests, body);
        var retryAfter = response.Headers.RetryAfter?.Delta;
        Assert.NotNull(retryAfter);
        Assert.InRange(retryAfter.Value, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(120));
        Assert.True(response.Headers.CacheControl?.NoStore);
        return retryAfter.Value;
    }

    #endregion

    #region Address Limit Tests

    [Fact]
    public async Task PostLogin_WhenAnAddressIsOverItsLimit_AnswersANavigationWithTheRefusalPage()
    {
        await using var factory = await CreateFactoryAsync(
            OpenIdSettingNames.RateLimitAddressPerMinute,
            limit: 3,
            CancellationToken.None
        );
        using var client = CreateClient(factory);
        await SpendTwoOfTheAddressLimitAsync(client, CancellationToken.None);

        using var refused = await PostSignInAttemptAsync(
            client,
            RemoteAddress,
            fetchMode: "navigate",
            CancellationToken.None
        );

        var body = await refused.Content.ReadAsStringAsync(CancellationToken.None);
        AssertRefusalHeaders(refused, body);
        Assert.Equal("text/html", refused.Content.Headers.ContentType?.MediaType);
        Assert.True(refused.Headers.TryGetValues("Content-Security-Policy", out var policies));
        var policy = Assert.Single(policies);
        Assert.StartsWith(
            "default-src 'none'; script-src 'nonce-",
            policy,
            StringComparison.Ordinal
        );
        Assert.Contains(
            $"<p id=\"rate-limited\" role=\"alert\" class=\"auth-error\">{RefusalMessage}</p>",
            body,
            StringComparison.Ordinal
        );
    }

    [Theory]
    [InlineData("cors")]
    [InlineData(null)]
    public async Task PostLogin_WhenAnAddressIsOverItsLimit_AnswersAnotherRequestWithTheProblemDocument(
        string? fetchMode
    )
    {
        await using var factory = await CreateFactoryAsync(
            OpenIdSettingNames.RateLimitAddressPerMinute,
            limit: 3,
            CancellationToken.None
        );
        using var client = CreateClient(factory);
        await SpendTwoOfTheAddressLimitAsync(client, CancellationToken.None);

        using var refused = await PostSignInAttemptAsync(
            client,
            RemoteAddress,
            fetchMode,
            CancellationToken.None
        );

        var body = await refused.Content.ReadAsStringAsync(CancellationToken.None);
        var retryAfter = AssertRefusalHeaders(refused, body);
        Assert.Equal("application/problem+json", refused.Content.Headers.ContentType?.MediaType);
        var document = JsonElement.Parse(body);
        Assert.Equal(429, document.GetProperty("status").GetInt32());
        Assert.Equal("Too Many Requests", document.GetProperty("title").GetString());
        Assert.Equal(
            "The request is over a rate limit. Retry it after the wait Retry-After gives.",
            document.GetProperty("detail").GetString()
        );
        Assert.Equal(
            (long)retryAfter.TotalSeconds,
            document.GetProperty(RetryAfterProblem.MemberName).GetInt64()
        );
    }

    [Fact]
    public async Task PostLogin_WhenAnAddressIsOverItsLimit_RefusesAPostWithoutAnAntiforgeryTokenBeforeItIsChecked()
    {
        await using var factory = await CreateFactoryAsync(
            OpenIdSettingNames.RateLimitAddressPerMinute,
            limit: 3,
            CancellationToken.None
        );
        using var client = CreateClient(factory);
        await SpendTheAddressLimitAsync(client, CancellationToken.None);
        using var request = new HttpRequestMessage(HttpMethod.Post, LoginPath);
        request.Headers.Add(TestRemoteAddressStartupFilter.HeaderName, RemoteAddress);
        request.Headers.Add(SecFetchModeHeaderName, "cors");
        request.Content = new FormUrlEncodedContent(
            new Dictionary<string, string> { ["username"] = "rate-limited-user" }
        );

        using var refused = await client.SendAsync(request, CancellationToken.None);

        var body = await refused.Content.ReadAsStringAsync(CancellationToken.None);
        AssertRefusalHeaders(refused, body);
        Assert.Equal("application/problem+json", refused.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task PostLogin_WhenAnotherAddressIsOverItsLimit_AdmitsTheAttempt()
    {
        await using var factory = await CreateFactoryAsync(
            OpenIdSettingNames.RateLimitAddressPerMinute,
            limit: 3,
            CancellationToken.None
        );
        using var client = CreateClient(factory);
        await SpendTheAddressLimitAsync(client, CancellationToken.None);

        using var admitted = await PostSignInAttemptAsync(
            client,
            OtherRemoteAddress,
            fetchMode: "navigate",
            CancellationToken.None
        );

        Assert.Equal(HttpStatusCode.Found, admitted.StatusCode);
    }

    #endregion

    #region Tenant Limit Tests

    [Fact]
    public async Task Discovery_WhenTheInteractiveSurfaceSpentTheTenantLimit_ReturnsTooManyRequests()
    {
        await using var factory = await CreateFactoryAsync(
            OpenIdSettingNames.RateLimitTenantPerMinute,
            limit: 2,
            CancellationToken.None
        );
        using var client = CreateClient(factory);
        using (var page = await client.GetAsync(LoginPagePath, CancellationToken.None))
            Assert.NotEqual(HttpStatusCode.TooManyRequests, page.StatusCode);
        using (var admitted = await client.GetAsync(DiscoveryPath, CancellationToken.None))
            Assert.Equal(HttpStatusCode.OK, admitted.StatusCode);

        using var refused = await client.GetAsync(DiscoveryPath, CancellationToken.None);

        var body = await refused.Content.ReadAsStringAsync(CancellationToken.None);
        AssertRefusalHeaders(refused, body);
        var document = JsonElement.Parse(body);
        Assert.Equal(
            OpenIdProtocol.ErrorCodes.TemporarilyUnavailable,
            document.GetProperty("error").GetString()
        );
    }

    #endregion

    /// <summary>
    /// A host whose requests take their remote address from the <see cref="TestRemoteAddressStartupFilter"/> header.
    /// </summary>
    private sealed class RemoteAddressApplicationFactory : HostApplicationFactory
    {
        /// <inheritdoc />
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);

            builder.ConfigureTestServices(serviceCollection =>
                serviceCollection.AddSingleton<IStartupFilter, TestRemoteAddressStartupFilter>()
            );
        }
    }
}
