// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NCode.Coordination;
using NCode.Identity.Coordination.EndToEnd.Tests.Infrastructure;
using Xunit;

namespace NCode.Identity.Coordination.EndToEnd.Tests;

/// <summary>
/// Proves that each host's composition starts on each networked provider: the provider keeps every guarantee
/// NCode.Identity's needs require, and the host holds a coordination session in its cluster.
/// </summary>
public sealed class CompositionEndToEndTests(ProviderContainersFixture fixture)
    : IClassFixture<ProviderContainersFixture>
{
    private static TimeSpan Timeout { get; } = TimeSpan.FromMinutes(1);

    #region AddIdentityCoordination

    [Theory]
    [InlineData("resp", "openid")]
    [InlineData("resp", "management-console")]
    [InlineData("resp", "directory")]
    [InlineData("postgresql", "openid")]
    [InlineData("postgresql", "management-console")]
    [InlineData("postgresql", "directory")]
    public async Task AddIdentityCoordination_NetworkedProvider_HoldsSession(
        string provider,
        string cluster
    )
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        var connectionString =
            provider == "resp" ? fixture.RespConnectionString : fixture.PostgreSqlConnectionString;
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    [DefaultRegistration.ProviderKey] = provider,
                    ["ConnectionStrings:" + DefaultRegistration.ConnectionStringName] =
                        connectionString,
                }
            )
            .Build();
        var settings = new HostApplicationBuilderSettings();
        var builder = Host.CreateEmptyApplicationBuilder(settings);
        builder.Services.AddLogging();
        builder.Services.AddIdentityCoordination(configuration, cluster);
        using var host = builder.Build();

        await host.StartAsync(cancellation.Token);
        var sessionService = host.Services.GetRequiredService<IHostSessionService>();
        await sessionService.WaitForSessionAsync(cancellation.Token);
        var state = sessionService.State;
        await host.StopAsync(cancellation.Token);

        Assert.Equal(HostSessionState.Active, state);
    }

    #endregion
}
