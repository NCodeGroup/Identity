// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NCode.Coordination;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.ManagementConsole;

/// <summary>
/// Proves the composition of the management console host's <c>Program</c> entry point.
/// </summary>
public sealed class ManagementConsoleProgramTests
{
    #region Server Header Tests

    [Fact]
    public async Task Kestrel_WhenTheHostIsBuilt_SendsNoServerHeader()
    {
        await using var factory = new ManagementConsoleApplicationFactory();

        var options = factory.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value;

        Assert.False(options.AddServerHeader);
    }

    #endregion

    #region Coordination Tests

    [Fact]
    public async Task Coordination_WhenTheHostStarts_HoldsASessionInItsCluster()
    {
        var timeout = TimeSpan.FromSeconds(30);
        using var cancellation = new CancellationTokenSource(timeout);
        await using var factory = new ManagementConsoleApplicationFactory();

        var sessionService = factory.Services.GetRequiredService<IHostSessionService>();
        await sessionService.WaitForSessionAsync(cancellation.Token);
        var options = factory
            .Services.GetRequiredService<IOptions<CoordinationHostOptions>>()
            .Value;

        Assert.Equal(HostSessionState.Active, sessionService.State);
        Assert.Equal("management-console", options.Cluster);
    }

    [Fact]
    public async Task Start_WhenTheCoordinationProviderIsNotRegistered_RefusesToStartNamingTheNeed()
    {
        await using var host = new ManagementConsoleApplicationFactory();
        await using var factory = host.WithWebHostBuilder(builder =>
            builder.UseSetting("Coordination:Provider", "absent")
        );

        var exception = Record.Exception(() => factory.Services);

        var message = exception?.ToString();

        Assert.Contains("'identity.dpop-proof-replay'", message);
    }

    #endregion
}
