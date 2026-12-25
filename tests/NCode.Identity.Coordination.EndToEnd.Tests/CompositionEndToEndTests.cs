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
/// Proves that each host's composition starts on the in-process provider and on each networked provider: the provider
/// keeps every guarantee NCode.Identity's needs require, and the host holds a coordination session in its cluster.
/// </summary>
public sealed class CompositionEndToEndTests(ProviderContainersFixture fixture)
    : IClassFixture<ProviderContainersFixture>
{
    private static TimeSpan Timeout { get; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Builds a host whose coordination <see cref="DefaultRegistration"/> composes on the provider named.
    /// </summary>
    /// <param name="provider">The provider name: <c>in-process</c>, <c>resp</c> or <c>postgresql</c>.</param>
    /// <param name="cluster">The cluster the host joins.</param>
    /// <returns>The host, not yet started.</returns>
    private IHost BuildHost(string provider, string cluster)
    {
        var values = new Dictionary<string, string?>
        {
            [DefaultRegistration.ProviderKey] = provider,
        };
        if (provider == "resp")
        {
            values["ConnectionStrings:" + DefaultRegistration.ConnectionStringName] =
                fixture.RespConnectionString;
        }
        else if (provider == "postgresql")
        {
            values["ConnectionStrings:" + DefaultRegistration.ConnectionStringName] =
                fixture.PostgreSqlConnectionString;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var settings = new HostApplicationBuilderSettings();
        var builder = Host.CreateEmptyApplicationBuilder(settings);
        builder.Services.AddLogging();
        builder.Services.AddIdentityCoordination(configuration, cluster);
        return builder.Build();
    }

    #region AddIdentityCoordination Tests

    [Theory]
    [InlineData("in-process", "openid")]
    [InlineData("in-process", "management-console")]
    [InlineData("in-process", "directory")]
    [InlineData("resp", "openid")]
    [InlineData("resp", "management-console")]
    [InlineData("resp", "directory")]
    [InlineData("postgresql", "openid")]
    [InlineData("postgresql", "management-console")]
    [InlineData("postgresql", "directory")]
    public async Task AddIdentityCoordination_Provider_HoldsSession(string provider, string cluster)
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        using var host = BuildHost(provider, cluster);

        await host.StartAsync(cancellation.Token);
        var sessionService = host.Services.GetRequiredService<IHostSessionService>();
        await sessionService.WaitForSessionAsync(cancellation.Token);
        var state = sessionService.State;
        await host.StopAsync(cancellation.Token);

        Assert.Equal(HostSessionState.Active, state);
    }

    #endregion
}
