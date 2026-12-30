// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Moq;
using NCode.Identity.Json;
using NCode.Identity.OpenId.Client;
using NCode.Identity.OpenId.GlobalDirectory.Server.RateLimiting;
using NCode.Identity.RateLimiting;
using NCode.Identity.Secrets.Persistence;
using NCode.LiveCollections;
using NCode.Registration;
using Xunit;

namespace NCode.Identity.OpenId.GlobalDirectory.Server;

public sealed class DirectoryServerRegistrationTests
{
    private const string ServerIssuer = "https://control-plane.example";
    private const string ControlPlaneCell = "control";
    private const string ControlPlaneTenantId = "root";

    private static WebApplication CreateApp(
        SqliteConnection connection,
        IReadOnlyDictionary<string, string?> values
    )
    {
        var validatorMock = new Mock<IIssuerAccessTokenValidator>(MockBehavior.Strict);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(values);
        builder.Services.AddDbContextFactory<DirectoryDbContext>(options =>
            options.UseSqlite(connection)
        );
        builder.Services.AddSingleton(validatorMock.Object);
        DirectoryServerTestOptions.AddSingleNodeCoordination(builder.Services);
        builder.Services.AddSingleton<
            IPublicJwksReader,
            DirectoryServerTestOptions.AcceptingPublicJwksReader
        >();
        new ServiceBuilder<OpenIdClientLibrary>(builder.Services).AddOpenIdDirectoryServer(
            builder.Configuration,
            builder.Services.AddRateLimitingServices()
        );

        var app = builder.Build();
        app.MapDirectory();
        return app;
    }

    /// <summary>
    /// Registers the directory server into a new service collection, with the rate-limiting library it requires.
    /// </summary>
    /// <returns>The <see cref="ServiceCollection"/> that holds the registrations.</returns>
    private static ServiceCollection RegisterDirectoryServer()
    {
        var serviceCollection = new ServiceCollection();
        var configurationBuilder = new ConfigurationBuilder();
        configurationBuilder.AddInMemoryCollection(
            new Dictionary<string, string?> { ["AllowedHosts"] = "localhost" }
        );
        var configuration = configurationBuilder.Build();
        var rateLimiting = serviceCollection.AddRateLimitingServices();

        new ServiceBuilder<OpenIdClientLibrary>(serviceCollection).AddOpenIdDirectoryServer(
            configuration,
            rateLimiting
        );

        return serviceCollection;
    }

    #region AddOpenIdDirectoryServer Tests

    [Fact]
    public async Task AddOpenIdDirectoryServer_WhenCalled_RegistersThePayloadSerializer()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await using var app = CreateApp(
            connection,
            new Dictionary<string, string?> { ["AllowedHosts"] = "localhost" }
        );

        Assert.NotNull(app.Services.GetService<IPersistedPayloadSerializer>());
    }

    [Fact]
    public void AddOpenIdDirectoryServer_WhenCalled_RegistersTheMoveOfferPruneService()
    {
        var serviceCollection = RegisterDirectoryServer();

        Assert.Contains(
            serviceCollection,
            descriptor =>
                descriptor.ServiceType == typeof(IHostedService)
                && descriptor.ImplementationType == typeof(TenantMoveOfferPruneService)
        );
    }

    [Fact]
    public void AddOpenIdDirectoryServer_WhenCalled_RegistersTheDirectoryRateLimitSurface()
    {
        var serviceCollection = RegisterDirectoryServer();

        Assert.Contains(
            serviceCollection,
            descriptor =>
                descriptor.ServiceType == typeof(IRateLimitSurface)
                && descriptor.ImplementationType == typeof(DirectoryRateLimitSurface)
        );
    }

    [Fact]
    public void AddOpenIdDirectoryServer_WhenCalled_RegistersTheDirectoryRateLimits()
    {
        var serviceCollection = RegisterDirectoryServer();

        Assert.Contains(
            serviceCollection,
            descriptor =>
                descriptor.ServiceType == typeof(ICollectionDataSource<RateLimitDescriptor>)
                && descriptor.ImplementationType == typeof(DirectoryRateLimitDescriptorDataSource)
        );
    }

    [Fact]
    public void AddOpenIdDirectoryServer_WithoutTheRateLimitingBuilder_Throws()
    {
        var serviceCollection = new ServiceCollection();
        var configuration = new ConfigurationBuilder().Build();
        var builder = new ServiceBuilder<OpenIdClientLibrary>(serviceCollection);

        Assert.Throws<ArgumentNullException>(() =>
            builder.AddOpenIdDirectoryServer(configuration, null!)
        );
    }

    #endregion

    #region StartAsync Tests

    [Fact]
    public async Task StartAsync_WhenTheDirectoryServerSectionIsMissing_ThrowsOptionsValidationException()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await using var app = CreateApp(
            connection,
            new Dictionary<string, string?> { ["AllowedHosts"] = "localhost" }
        );

        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() =>
            app.StartAsync()
        );

        Assert.Contains("DirectoryServer:Issuer", exception.Message);
        Assert.Contains("DirectoryServer:ControlPlane:Cell", exception.Message);
        Assert.Contains("DirectoryServer:ControlPlane:TenantId", exception.Message);
    }

    [Fact]
    public async Task StartAsync_WhenTheOptionsAreValid_Starts()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        await using var app = CreateApp(
            connection,
            DirectoryServerTestOptions.Create(ControlPlaneCell, ControlPlaneTenantId, ServerIssuer)
        );

        var dbContextFactory = app.Services.GetRequiredService<
            IDbContextFactory<DirectoryDbContext>
        >();
        await using (var dbContext = await dbContextFactory.CreateDbContextAsync())
        {
            await dbContext.Database.EnsureCreatedAsync();
        }

        await app.StartAsync();
        await app.StopAsync();
    }

    #endregion
}
