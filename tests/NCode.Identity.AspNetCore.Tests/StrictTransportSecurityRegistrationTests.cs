// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace NCode.Identity.AspNetCore.Tests;

public sealed class StrictTransportSecurityRegistrationTests : BaseTests
{
    #region UseStrictTransportSecurity Tests

    [Fact]
    public async Task UseStrictTransportSecurity_OverHttps_SendsTheDefaultPolicy()
    {
        var header = await SendAsync(
            [],
            Environments.Production,
            "https",
            "id.example.com",
            CancellationToken.None
        );

        Assert.Equal("max-age=31536000; includeSubDomains", header);
    }

    [Fact]
    public async Task UseStrictTransportSecurity_WithPreload_SendsPreload()
    {
        var header = await SendAsync(
            new Dictionary<string, string?>
            {
                ["StrictTransportSecurity:MaxAge"] = "730.00:00:00",
                ["StrictTransportSecurity:Preload"] = "true",
            },
            Environments.Production,
            "https",
            "id.example.com",
            CancellationToken.None
        );

        Assert.Equal("max-age=63072000; includeSubDomains; preload", header);
    }

    [Fact]
    public async Task UseStrictTransportSecurity_WithoutSubdomains_SendsMaxAgeOnly()
    {
        var header = await SendAsync(
            new Dictionary<string, string?>
            {
                ["StrictTransportSecurity:IncludeSubDomains"] = "false",
            },
            Environments.Production,
            "https",
            "id.example.com",
            CancellationToken.None
        );

        Assert.Equal("max-age=31536000", header);
    }

    [Fact]
    public async Task UseStrictTransportSecurity_LocalDevelopmentEnabled_SendsNoHeader()
    {
        var header = await SendAsync(
            new Dictionary<string, string?> { ["LocalDevelopment:Enabled"] = "true" },
            Environments.Development,
            "https",
            "id.example.com",
            CancellationToken.None
        );

        Assert.Null(header);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Staging")]
    public async Task UseStrictTransportSecurity_LocalDevelopmentAbsent_SendsTheDefaultPolicy(
        string environmentName
    )
    {
        var header = await SendAsync(
            [],
            environmentName,
            "https",
            "id.example.com",
            CancellationToken.None
        );

        Assert.Equal("max-age=31536000; includeSubDomains", header);
    }

    [Fact]
    public async Task UseStrictTransportSecurity_LocalDevelopmentDisabled_SendsTheDefaultPolicy()
    {
        var header = await SendAsync(
            new Dictionary<string, string?> { ["LocalDevelopment:Enabled"] = "false" },
            Environments.Development,
            "https",
            "id.example.com",
            CancellationToken.None
        );

        Assert.Equal("max-age=31536000; includeSubDomains", header);
    }

    [Fact]
    public async Task UseStrictTransportSecurity_WhenDisabled_SendsNothing()
    {
        var header = await SendAsync(
            new Dictionary<string, string?> { ["StrictTransportSecurity:Enabled"] = "false" },
            Environments.Production,
            "https",
            "id.example.com",
            CancellationToken.None
        );

        Assert.Null(header);
    }

    [Fact]
    public async Task UseStrictTransportSecurity_OverHttp_SendsNothing()
    {
        var header = await SendAsync(
            [],
            Environments.Production,
            "http",
            "id.example.com",
            CancellationToken.None
        );

        Assert.Null(header);
    }

    [Theory]
    [InlineData("localhost")]
    [InlineData("127.0.0.1")]
    [InlineData("[::1]")]
    public async Task UseStrictTransportSecurity_ToALoopbackHost_SendsNothing(string host)
    {
        var header = await SendAsync(
            [],
            Environments.Production,
            "https",
            host,
            CancellationToken.None
        );

        Assert.Null(header);
    }

    [Fact]
    public async Task UseStrictTransportSecurity_ToAnExcludedHost_SendsNothing()
    {
        var header = await SendAsync(
            new Dictionary<string, string?>
            {
                ["StrictTransportSecurity:ExcludedHosts:0"] = "internal.example.com",
            },
            Environments.Production,
            "https",
            "internal.example.com",
            CancellationToken.None
        );

        Assert.Null(header);
    }

    #endregion

    #region AddStrictTransportSecurity Tests

    [Fact]
    public async Task AddStrictTransportSecurity_WhenAnOptionIsInvalid_Throws()
    {
        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() =>
            SendAsync(
                    new Dictionary<string, string?>
                    {
                        ["StrictTransportSecurity:MaxAge"] = "-00:00:01",
                    },
                    Environments.Production,
                    "https",
                    "id.example.com",
                    CancellationToken.None
                )
                .AsTask()
        );

        Assert.Contains(
            "StrictTransportSecurity:MaxAge",
            exception.Message,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task AddStrictTransportSecurity_WhenSectionHasUnknownKey_Throws()
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SendAsync(
                    new Dictionary<string, string?>
                    {
                        ["StrictTransportSecurity:MaxAgeSeconds"] = "10",
                    },
                    Environments.Production,
                    "https",
                    "id.example.com",
                    CancellationToken.None
                )
                .AsTask()
        );

        Assert.Contains("'StrictTransportSecurity'", exception.Message, StringComparison.Ordinal);
        Assert.Contains(
            "'StrictTransportSecurity:MaxAgeSeconds'",
            exception.Message,
            StringComparison.Ordinal
        );
    }

    #endregion

    private static async ValueTask<string?> SendAsync(
        Dictionary<string, string?> configurationData,
        string environmentName,
        string scheme,
        string host,
        CancellationToken cancellationToken
    )
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(configurationData)
            .Build();

        var serviceCollection = new ServiceCollection();
        serviceCollection.AddLogging();
        serviceCollection.AddSingleton<IHostEnvironment>(
            new TestHostEnvironment { EnvironmentName = environmentName }
        );
        serviceCollection.AddStrictTransportSecurity(configuration);

        await using var serviceProvider = serviceCollection.BuildServiceProvider();

        var app = new ApplicationBuilder(serviceProvider);
        app.UseStrictTransportSecurity();
        app.Run(_ => Task.CompletedTask);

        var context = new DefaultHttpContext { RequestServices = serviceProvider };
        context.Request.Scheme = scheme;
        context.Request.Host = new HostString(host);

        await app.Build()(context);

        var value = context.Response.Headers.StrictTransportSecurity;
        return value.Count == 0 ? null : value.ToString();
    }

    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;

        public string ApplicationName { get; set; } = string.Empty;

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
