// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NCode.Coordination;
using Xunit;

namespace NCode.Identity.Coordination.Tests;

public class DefaultRegistrationTests
{
    private const string Cluster = "identity-tests";

    private static TimeSpan Timeout { get; } = TimeSpan.FromSeconds(30);

    private static IConfiguration CreateConfiguration(
        params IEnumerable<(string Key, string? Value)> values
    )
    {
        var pairs = values.Select(x => KeyValuePair.Create(x.Key, x.Value));
        return new ConfigurationBuilder().AddInMemoryCollection(pairs).Build();
    }

    private static IHost BuildHost(
        IConfiguration configuration,
        Action<IServiceCollection>? configureServices = null
    )
    {
        var settings = new HostApplicationBuilderSettings();
        var builder = Host.CreateEmptyApplicationBuilder(settings);
        builder.Services.AddLogging();
        builder.Services.AddIdentityCoordination(configuration, Cluster);
        configureServices?.Invoke(builder.Services);
        return builder.Build();
    }

    #region AddIdentityCoordination Tests

    [Fact]
    public async Task AddIdentityCoordination_WeakProvider_FailsStartNamingRequirement()
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        var configuration = CreateConfiguration(
            (DefaultRegistration.ProviderKey, WeakProvider.Name)
        );
        using var host = BuildHost(
            configuration,
            serviceCollection =>
                serviceCollection.AddCoordination(builder =>
                    builder.AddProvider(_ => new WeakProvider())
                )
        );

        var exception = await Assert.ThrowsAsync<CoordinationCompositionException>(() =>
            host.StartAsync(cancellation.Token)
        );

        Assert.Contains("'identity.dpop-proof-replay'", exception.Message);
        Assert.Contains("'weak'", exception.Message);
    }

    [Theory]
    [InlineData("resp")]
    [InlineData("postgresql")]
    public void AddIdentityCoordination_NoConnectionString_Throws(string provider)
    {
        var configuration = CreateConfiguration((DefaultRegistration.ProviderKey, provider));
        var serviceCollection = new ServiceCollection();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            serviceCollection.AddIdentityCoordination(configuration, Cluster)
        );

        Assert.Contains("ConnectionStrings:coordination", exception.Message);
    }

    [Fact]
    public async Task AddIdentityCoordination_HostSection_OverridesDefaults()
    {
        var configuration = CreateConfiguration(
            ("Coordination:Host:NodeId", "node-1"),
            ("Coordination:Host:Address", "10.0.0.1:8080")
        );
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLogging();
        serviceCollection.AddMetrics();
        serviceCollection.AddIdentityCoordination(configuration, Cluster);
        await using var serviceProvider = serviceCollection.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }
        );

        var options = serviceProvider.GetRequiredService<IOptions<CoordinationHostOptions>>().Value;

        Assert.Equal(Cluster, options.Cluster);
        Assert.Equal("node-1", options.NodeId);
        Assert.Equal("10.0.0.1:8080", options.Address);
    }

    [Fact]
    public void AddIdentityCoordination_Composition_RegistersTheHostSessionAndHealthCheck()
    {
        var configuration = CreateConfiguration();
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddIdentityCoordination(configuration, Cluster);

        Assert.Contains(
            serviceCollection,
            descriptor => descriptor.ServiceType == typeof(IHostSessionService)
        );
        Assert.Contains(
            serviceCollection,
            descriptor =>
                descriptor.ServiceType == typeof(IConfigureOptions<HealthCheckServiceOptions>)
        );
    }

    [Fact]
    public async Task AddIdentityCoordination_UnknownProvider_FailsStartNamingRequirement()
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        var configuration = CreateConfiguration((DefaultRegistration.ProviderKey, "absent"));
        using var host = BuildHost(configuration);

        var exception = await Assert.ThrowsAsync<CoordinationCompositionException>(() =>
            host.StartAsync(cancellation.Token)
        );

        Assert.Contains("'identity.dpop-proof-replay'", exception.Message);
    }

    [Theory]
    [InlineData("Coordination:Provder")]
    [InlineData("Coordination:Hosts")]
    public void AddIdentityCoordination_UnknownCoordinationKey_Throws(string key)
    {
        var configuration = CreateConfiguration((key, "value"));
        var serviceCollection = new ServiceCollection();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            serviceCollection.AddIdentityCoordination(configuration, Cluster)
        );

        Assert.Contains(key, exception.Message);
    }

    [Fact]
    public async Task AddIdentityCoordination_UnknownHostKey_FailsStart()
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        var configuration = CreateConfiguration(("Coordination:Host:NodeName", "node-1"));
        using var host = BuildHost(configuration);

        var exception = await Record.ExceptionAsync(() => host.StartAsync(cancellation.Token));

        Assert.NotNull(exception);
        Assert.Contains("NodeName", exception.ToString());
    }

    [Fact]
    public void AddIdentityCoordination_NullServiceCollection_Throws()
    {
        var configuration = CreateConfiguration();

        var exception = Assert.Throws<ArgumentNullException>(() =>
            DefaultRegistration.AddIdentityCoordination(null!, configuration, Cluster)
        );

        Assert.Equal("serviceCollection", exception.ParamName);
    }

    [Fact]
    public void AddIdentityCoordination_NullConfiguration_Throws()
    {
        var serviceCollection = new ServiceCollection();

        var exception = Assert.Throws<ArgumentNullException>(() =>
            serviceCollection.AddIdentityCoordination(null!, Cluster)
        );

        Assert.Equal("configuration", exception.ParamName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void AddIdentityCoordination_BlankCluster_Throws(string? cluster)
    {
        var configuration = CreateConfiguration();
        var serviceCollection = new ServiceCollection();

        var exception = Assert.ThrowsAny<ArgumentException>(() =>
            serviceCollection.AddIdentityCoordination(configuration, cluster!)
        );

        Assert.Equal("cluster", exception.ParamName);
    }

    #endregion
}
