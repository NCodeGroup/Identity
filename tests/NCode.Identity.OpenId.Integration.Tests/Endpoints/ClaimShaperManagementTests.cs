// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.OpenId.Authentication.ClaimShaping;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using NCode.Identity.OpenId.Settings;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Endpoints;

// The management API reports the claim shapers the server registers, in the order they run, and the shapers that apply
// to a client, and only a caller with authority reads either. See ADR-1570.
public class ClaimShaperManagementTests
{
    private const string CapabilitiesPath = "/api/capabilities";
    private const string ClientId = "it-shaper-management-client";
    private const string ClientSecret = "shaper-management-client-secret-value";
    private const string CallerClientId = "it-shaper-management-caller";
    private const string CallerName = "shaper-management-caller";
    private const string CallerPassword = "shaper-management-caller-password";
    private const string RedirectUri = "https://client.example/callback";

    #region Scaffolding

    private static string ClientRoute(string clientId) =>
        $"/api/tenants/{HostApplicationFactory.TenantId}/clients/{clientId}/claim-shapers";

    private sealed class ShaperFactory : BootstrapAdminApplicationFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);

            builder.ConfigureTestServices(serviceCollection =>
            {
                Register(serviceCollection, "blue", isRequired: false, after: []);
                Register(serviceCollection, "green", isRequired: false, after: ["blue"]);
                Register(serviceCollection, "audit", isRequired: true, after: ["blue"]);
            });
        }

        private static void Register(
            IServiceCollection serviceCollection,
            string name,
            bool isRequired,
            IReadOnlyList<string> after
        )
        {
            serviceCollection.AddSingleton<NoopShaper>();
            serviceCollection.AddSingleton(
                new ClaimShaperRegistration
                {
                    Name = name,
                    Stages = [ClaimShapingStages.AccessToken],
                    After = [.. after],
                    IsRequired = isRequired,
                    ShaperType = typeof(NoopShaper),
                }
            );
        }
    }

    private sealed class NoopShaper : IClaimShaper
    {
        public ValueTask ShapeAsync(
            ClaimShapingContext context,
            CancellationToken cancellationToken
        ) => ValueTask.CompletedTask;
    }

    #endregion

    #region Capabilities Tests

    [Fact]
    public async Task Capabilities_RegisteredShapers_AreListedInOrder()
    {
        await using var factory = new ShaperFactory();
        using var administrator = await factory.CreateAdministratorClientAsync(
            CancellationToken.None
        );

        using var response = await administrator.GetAsync(CapabilitiesPath, CancellationToken.None);

        var body = await response.Content.ReadAsStringAsync(CancellationToken.None);
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        var shapers = JsonElement.Parse(body).GetProperty("claimShapers").EnumerateArray().ToList();
        var names = shapers.Select(x => x.GetProperty("name").GetString()).ToList();
        Assert.Equal(["blue", "green", "audit"], names);
        Assert.Equal(
            0,
            shapers[0].GetProperty("order").GetProperty(ClaimShapingStages.AccessToken).GetInt32()
        );
        Assert.Equal(
            1,
            shapers[1].GetProperty("order").GetProperty(ClaimShapingStages.AccessToken).GetInt32()
        );
        Assert.False(shapers[0].GetProperty("isRequired").GetBoolean());
        Assert.True(shapers[2].GetProperty("isRequired").GetBoolean());
    }

    #endregion

    #region ClientClaimShapers Tests

    [Fact]
    public async Task ClientClaimShapers_Selection_ListsSelectedAndRequired()
    {
        await using var factory = new ShaperFactory();
        await factory.SeedSharedSecretClientWithSettingsAsync(
            ClientId,
            ClientSecret,
            OpenIdProtocol.ClientAuthenticationMethods.ClientSecretPost,
            new Dictionary<string, object> { [OpenIdSettingNames.ClaimShapers] = new[] { "blue" } },
            [],
            CancellationToken.None
        );
        using var administrator = await factory.CreateAdministratorClientAsync(
            CancellationToken.None
        );

        using var response = await administrator.GetAsync(
            ClientRoute(ClientId),
            CancellationToken.None
        );

        var body = await response.Content.ReadAsStringAsync(CancellationToken.None);
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        var applying = JsonElement
            .Parse(body)
            .GetProperty("stages")
            .GetProperty(ClaimShapingStages.AccessToken)
            .EnumerateArray()
            .Select(x => x.GetString())
            .ToList();
        Assert.Equal(["blue", "audit"], applying);
    }

    #endregion

    #region ClaimShaperReads Tests

    [Fact]
    public async Task ClaimShaperReads_CallerWithoutAuthority_AreRefused()
    {
        await using var factory = new ShaperFactory();
        await factory.SeedSharedSecretClientWithSettingsAsync(
            ClientId,
            ClientSecret,
            OpenIdProtocol.ClientAuthenticationMethods.ClientSecretPost,
            new Dictionary<string, object>(),
            [],
            CancellationToken.None
        );
        await factory.SeedLocalAccountAsync(CallerName, CallerPassword, CancellationToken.None);
        await factory.SeedPublicClientAsync(CallerClientId, [RedirectUri], CancellationToken.None);

        using var anonymous = factory.CreateClient();
        using var unauthenticated = await anonymous.GetAsync(
            CapabilitiesPath,
            CancellationToken.None
        );
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);

        using var caller = await factory.CreateManagementUserClientAsync(
            CallerClientId,
            RedirectUri,
            CallerName,
            CallerPassword,
            "openid read:clients",
            CancellationToken.None
        );
        foreach (var clientId in new[] { ClientId, "made-up-client" })
        {
            using var response = await caller.GetAsync(
                ClientRoute(clientId),
                CancellationToken.None
            );
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    #endregion
}
