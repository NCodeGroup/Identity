// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.OpenId.Client;

namespace NCode.Identity.OpenId.Integration.Tests.Infrastructure;

/// <summary>
/// A <see cref="BootstrapAdminApplicationFactory"/> whose tenants are served by host name at
/// <c>https://{tenantId}.auth.test</c>, and whose <c>upstream</c> transport reaches those tenants in process: a tenant
/// that holds an <c>oidc</c> connection to another tenant of the host calls it through the test server, because the
/// outbound forgery guard refuses the loopback address the test server has.
/// </summary>
public sealed class FederatedTenantsApplicationFactory()
    : BootstrapAdminApplicationFactory(
        new Dictionary<string, string?>
        {
            ["OpenId:TenantResolution:StrategyCode"] = OpenIdConstants
                .TenantStrategyCodes
                .DynamicByHost,
            ["OpenId:TenantResolution:Root:Issuer"] = "http://localhost",
            ["OpenId:TenantResolution:DynamicByHost:IssuerTemplate"] =
                CellApplicationFactory.IssuerTemplate,
            ["OpenId:Platform:Settings:grant_types_supported:0"] = OpenIdProtocol
                .GrantTypes
                .AuthorizationCode,
            ["OpenId:Platform:Settings:grant_types_supported:1"] = OpenIdProtocol
                .GrantTypes
                .ClientCredentials,
            ["OpenId:Platform:Settings:grant_types_supported:2"] = OpenIdProtocol
                .GrantTypes
                .RefreshToken,
            ["OpenId:Platform:Settings:grant_types_supported:3"] = OpenIdProtocol
                .GrantTypes
                .TokenExchange,
        },
        CellApplicationFactory.RootTenantId
    )
{
    /// <summary>
    /// Gets the clock of the host, which every tenant of the host shares.
    /// </summary>
    public OffsetTimeProvider Clock { get; } = new();

    /// <inheritdoc />
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.ConfigureTestServices(serviceCollection =>
        {
            serviceCollection
                .AddHttpClient(OpenIdClientDefaults.UpstreamHttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => Server.CreateHandler());
            serviceCollection.AddSingleton<TimeProvider>(Clock);
        });
    }
}
