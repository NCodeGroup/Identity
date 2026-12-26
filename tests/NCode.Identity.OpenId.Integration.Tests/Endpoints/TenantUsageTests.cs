// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.OpenId.Authentication.Usage;
using NCode.Identity.OpenId.Host;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Persistence.Stores;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Endpoints;

// A tenant's admitted requests reach the durable usage ledger through each replica's periodic flush and are read back
// through the management API (ADR-1199).
public class TenantUsageTests
{
    private const string UsagePath = $"/api/tenants/{HostApplicationFactory.TenantId}/usage";

    private static IReadOnlyDictionary<string, string?> NoSettings { get; } =
        new Dictionary<string, string?>();

    #region Helpers

    private static WebApplicationFactory<HostApiMarker> CreateFactory(
        BootstrapAdminApplicationFactory host
    ) =>
        host.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(serviceCollection =>
                serviceCollection.Configure<TenantUsageOptions>(options =>
                    options.FlushInterval = TimeSpan.FromMilliseconds(50)
                )
            )
        );

    private static BootstrapAdminApplicationFactory CreateHost(
        IReadOnlyDictionary<string, string?> settings
    )
    {
        var configuration = new Dictionary<string, string?>();
        foreach (var (name, value) in settings)
            configuration[$"OpenId:Platform:Settings:{name}"] = value;

        return new BootstrapAdminApplicationFactory(configuration);
    }

    // The ledger is written by the periodic flush, so poll until the meter reaches the expected count.
    private static async ValueTask<JsonElement> WaitForUsageAsync(
        HttpClient administrator,
        string meter,
        long expected,
        CancellationToken cancellationToken
    )
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            using var response = await administrator.GetAsync(UsagePath, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            Assert.True(response.StatusCode == HttpStatusCode.OK, body);
            var usage = JsonElement.Parse(body);
            if (GetCount(usage, meter) >= expected || DateTime.UtcNow > deadline)
                return usage;
            await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
        }
    }

    private static HttpClient CreateClient(WebApplicationFactory<HostApiMarker> factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    // An anonymous token request is metered: the endpoint rejects it, but no rate limit or quota refuses it.
    private static async ValueTask<HttpStatusCode> PostAnonymousTokenRequestAsync(
        HttpClient client,
        CancellationToken cancellationToken
    )
    {
        using var content = new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["grant_type"] = OpenIdProtocol.GrantTypes.ClientCredentials,
            }
        );
        using var response = await client.PostAsync("/oauth2/token", content, cancellationToken);
        return response.StatusCode;
    }

    private static long GetCount(JsonElement usage, string meter) =>
        usage
            .GetProperty("entries")
            .EnumerateArray()
            .Where(entry => entry.GetProperty("meter").GetString() == meter)
            .Sum(entry => entry.GetProperty("count").GetInt64());

    #endregion

    #region Usage Tests

    [Fact]
    public async Task GetUsage_AfterAdmittedRequests_ReturnsTheFlushedCounts()
    {
        await using var host = CreateHost(NoSettings);
        await using var factory = CreateFactory(host);
        using var administrator =
            await BootstrapAdminApplicationFactory.TokenRequest.CreateClientAsync(
                factory,
                CancellationToken.None
            );
        var client = CreateClient(factory);

        for (var i = 0; i < 3; ++i)
        {
            var anonymousStatusCode = await PostAnonymousTokenRequestAsync(
                client,
                CancellationToken.None
            );
            Assert.NotEqual(HttpStatusCode.TooManyRequests, anonymousStatusCode);
        }

        // The ledger is written by the periodic flush, so poll until the counts arrive. The three anonymous token
        // requests and the administrator's token request are admitted requests; the administrator's is also a
        // confidential client's token request.
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        JsonElement usage;
        while (true)
        {
            using var response = await administrator.GetAsync(UsagePath);
            var body = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.OK, body);
            usage = JsonElement.Parse(body);
            if (GetCount(usage, TenantUsageMeters.Requests) >= 4 || DateTime.UtcNow > deadline)
                break;
            await Task.Delay(TimeSpan.FromMilliseconds(100));
        }

        Assert.Equal(HostApplicationFactory.TenantId, usage.GetProperty("tenantId").GetString());
        Assert.InRange(
            DateOnly.Parse(usage.GetProperty("to").GetString()!, CultureInfo.InvariantCulture),
            today,
            today.AddDays(1)
        );
        Assert.True(GetCount(usage, TenantUsageMeters.Requests) >= 4, usage.ToString());
        Assert.True(GetCount(usage, TenantUsageMeters.TokenRequests) >= 1, usage.ToString());
    }

    [Fact]
    public async Task GetUsage_WhenTheTierAdmitsOverage_ReportsTheOverageUntilItsCeiling()
    {
        await using var host = CreateHost(
            new Dictionary<string, string?>
            {
                [OpenIdSettingNames.QuotaTenantRequestsPerDay] = "2",
                [OpenIdSettingNames.QuotaTenantRequestsOveragePerDay] = "2",
            }
        );
        await using var factory = CreateFactory(host);
        using var administrator =
            await BootstrapAdminApplicationFactory.TokenRequest.CreateClientAsync(
                factory,
                CancellationToken.None
            );
        var client = CreateClient(factory);

        // The administrator's token request spent the first of the two requests the quota allows; the first anonymous
        // token request spends the second, the next two are admitted as overage, and the overage ceiling refuses the
        // last. Discovery is public metadata, so it spends neither (ADR-1198).
        using var discovery = await client.GetAsync("/.well-known/openid-configuration");
        Assert.Equal(HttpStatusCode.OK, discovery.StatusCode);

        var statusCodes = new List<HttpStatusCode>();
        for (var i = 0; i < 4; ++i)
        {
            var statusCode = await PostAnonymousTokenRequestAsync(client, CancellationToken.None);
            statusCodes.Add(statusCode);
        }

        Assert.DoesNotContain(HttpStatusCode.TooManyRequests, statusCodes[..3]);
        Assert.Equal(HttpStatusCode.TooManyRequests, statusCodes[3]);

        var usage = await WaitForUsageAsync(
            administrator,
            TenantUsageMeters.Requests,
            4,
            CancellationToken.None
        );
        usage = await WaitForUsageAsync(
            administrator,
            TenantUsageMeters.RequestsOverage,
            2,
            CancellationToken.None
        );
        Assert.Equal(4, GetCount(usage, TenantUsageMeters.Requests));
        Assert.Equal(2, GetCount(usage, TenantUsageMeters.RequestsOverage));
    }

    [Fact]
    public async Task GetUsage_WhenTheClientLimitRefusesARequest_DoesNotRecordIt()
    {
        // The per-client limit refuses inside the token endpoint, after the tenant-wide limits admitted the request; a
        // refused request is not usage (ADR-1199).
        await using var host = CreateHost(
            new Dictionary<string, string?> { [OpenIdSettingNames.RateLimitClientPerMinute] = "1" }
        );
        await using var factory = CreateFactory(host);
        using var administrator =
            await BootstrapAdminApplicationFactory.TokenRequest.CreateClientAsync(
                factory,
                CancellationToken.None
            );
        var client = CreateClient(factory);

        using var refusedRequest = BootstrapAdminApplicationFactory.TokenRequest.CreateMessage();
        using var refused = await client.SendAsync(refusedRequest);
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        var anonymousStatusCode = await PostAnonymousTokenRequestAsync(
            client,
            CancellationToken.None
        );
        Assert.NotEqual(HttpStatusCode.TooManyRequests, anonymousStatusCode);

        // The administrator's token request and the anonymous one are usage; the refused request is not. Wait for both,
        // then for a few more flushes, so a recorded refusal would have reached the ledger too.
        await WaitForUsageAsync(
            administrator,
            TenantUsageMeters.Requests,
            2,
            CancellationToken.None
        );
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        var usage = await WaitForUsageAsync(
            administrator,
            TenantUsageMeters.Requests,
            2,
            CancellationToken.None
        );
        Assert.Equal(2, GetCount(usage, TenantUsageMeters.Requests));
        Assert.Equal(1, GetCount(usage, TenantUsageMeters.TokenRequests));
    }

    [Fact]
    public async Task GetUsage_WhenTheRangeIsReversed_ReturnsValidationProblem()
    {
        await using var host = CreateHost(NoSettings);
        await using var factory = CreateFactory(host);
        using var administrator =
            await BootstrapAdminApplicationFactory.TokenRequest.CreateClientAsync(
                factory,
                CancellationToken.None
            );

        using var response = await administrator.GetAsync(
            $"{UsagePath}?from=2026-01-02&to=2026-01-01"
        );

        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, body);
        Assert.Contains("\"from\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetUsage_WhenAnonymous_ReturnsUnauthorized()
    {
        await using var host = CreateHost(NoSettings);
        await using var factory = CreateFactory(host);
        var client = CreateClient(factory);

        using var response = await client.GetAsync(UsagePath);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    #endregion

    #region Shutdown Tests

    [Fact]
    public async Task HostStop_AfterAdmittedRequests_AddsTheirUsageToTheLedger()
    {
        // The default one-minute flush interval means only the final flush at the host's stop writes the ledger. The
        // factory shares its in-memory database with the host it derives, so the parent factory reads what the stopped
        // host added.
        await using var host = CreateHost(NoSettings);
        var recordingHost = host.WithWebHostBuilder(_ => { });
        var client = CreateClient(recordingHost);
        for (var i = 0; i < 3; ++i)
        {
            var anonymousStatusCode = await PostAnonymousTokenRequestAsync(
                client,
                CancellationToken.None
            );
            Assert.NotEqual(HttpStatusCode.TooManyRequests, anonymousStatusCode);
        }

        await recordingHost.DisposeAsync();

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var storeManagerFactory = host.Services.GetRequiredService<IStoreManagerFactory>();
        await using var storeManager = await storeManagerFactory.CreateAsync(
            CancellationToken.None
        );
        var usage = await storeManager
            .GetStore<ITenantUsageStore>()
            .ListAsync(
                HostApplicationFactory.TenantId,
                today.AddDays(-1),
                today.AddDays(1),
                CancellationToken.None
            );
        Assert.Equal(
            3L,
            usage
                .Where(entry => entry.Meter == TenantUsageMeters.Requests)
                .Sum(entry => entry.Count)
        );
    }

    #endregion
}
