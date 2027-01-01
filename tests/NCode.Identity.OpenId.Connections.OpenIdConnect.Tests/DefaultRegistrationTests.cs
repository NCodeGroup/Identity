// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NCode.Identity.OpenId.Authentication.OutboundHttp;
using NCode.Identity.OpenId.Client;
using NCode.Identity.OpenId.Client.Options;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.Settings;
using NCode.Jose;
using NCode.Jwt;
using NCode.Registration;
using NCode.Secrets;
using Xunit;

namespace NCode.Identity.OpenId.Connections.OpenIdConnect.Tests;

public class DefaultRegistrationTests : BaseTests
{
    private const string Issuer = "https://10.0.0.1";

    private ServiceCollection CreateServices(out IServiceBuilder<OpenIdClientLibrary> clientBuilder)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(new FakeTimeProvider(DateTimeOffset.UnixEpoch));
        var guard = new DefaultOutboundHttpForgeryGuard([]);
        services.AddSingleton<IOutboundHttpForgeryGuard>(guard);
        services.AddSingleton(CreateStrictMock<IConnectionClaimMappingValidator>().Object);
        services.AddSingleton(CreateStrictMock<IConnectionCredentialProvider>().Object);
        clientBuilder = services
            .AddSecretsLibrary()
            .AddJoseLibrary()
            .AddJwtLibrary()
            .AddOpenIdClientLibrary();
        services.Configure<OpenIdClientOptions>(options =>
            options.RetryDelay = TimeSpan.FromMilliseconds(1)
        );
        return services;
    }

    #region AddOpenIdConnectConnections Tests

    [Fact]
    public async Task AddOpenIdConnectConnections_WhenCalled_RegistersTheStrategy()
    {
        var services = CreateServices(out var clientBuilder);

        clientBuilder.AddOpenIdConnectConnections();

        await using var provider = services.BuildServiceProvider();
        var strategy = Assert.Single(provider.GetServices<IConnectionStrategy>());
        Assert.IsType<OpenIdConnectConnectionStrategy>(strategy);
        Assert.NotNull(provider.GetRequiredService<OpenIdConnectProvider>());
    }

    [Fact]
    public async Task AddOpenIdConnectConnections_WhenTheIssuerResolvesToAPrivateAddress_RefusesTheCall()
    {
        var services = CreateServices(out var clientBuilder);
        clientBuilder.AddOpenIdConnectConnections();
        await using var serviceProvider = services.BuildServiceProvider();
        var provider = new OpenIdConnectProvider(
            serviceProvider.GetRequiredService<IProviderMetadataResolver>(),
            serviceProvider.GetRequiredService<IProviderKeySetResolver>(),
            CreateStrictMock<IConnectionCredentialProvider>().Object,
            NullLogger<OpenIdConnectProvider>.Instance
        );
        var options = new OpenIdConnectConnectionOptions
        {
            Issuer = Issuer,
            ClientId = "client-1",
            ClientAuthenticationMethod = OpenIdProtocol
                .ClientAuthenticationMethods
                .ClientSecretBasic,
            Scopes = ["openid"],
            ClaimMapping = new ConnectionClaimMapping(),
        };
        var connection = new ResolvedConnection
        {
            Connection = new ConnectionSignInProjection
            {
                TenantId = "acme",
                ConnectionId = "connection-1",
                Name = "corp",
                Strategy = "oidc",
                DisplayName = "Corp",
                IsEnabled = true,
                Options = JsonSerializer.Deserialize<JsonElement>("{}"),
                Settings = JsonSerializer.Deserialize<JsonElement>("{}"),
            },
            Strategy = CreateStrictMock<IConnectionStrategy>().Object,
            Settings = CreateStrictMock<IReadOnlySettingCollection>().Object,
        };

        var metadata = await provider.GetMetadataOrDefaultAsync(
            connection,
            options,
            CancellationToken.None
        );

        Assert.Null(metadata);
    }

    #endregion
}
