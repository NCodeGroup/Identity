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
/// Proves that a host finds its Valkey primary through the Sentinels its connection parts name, over TLS that it
/// verifies against a private authority and with a password for each side, and that it follows a failover.
/// </summary>
public sealed class SentinelEndToEndTests(SentinelContainerFixture fixture)
    : IClassFixture<SentinelContainerFixture>
{
    private static TimeSpan Timeout { get; } = TimeSpan.FromMinutes(2);

    private static TimeSpan RetryPause { get; } = TimeSpan.FromMilliseconds(200);

    private static RecordLifetime RecordLifetime { get; } =
        RecordLifetime.ForTimeToLive(new TimeToLive(TimeSpan.FromMinutes(5)));

    /// <summary>
    /// Builds a host whose <c>resp</c> provider connects with parts that name the fixture's Sentinels.
    /// </summary>
    /// <param name="serviceName">The name of the service the parts ask the Sentinels for.</param>
    /// <returns>The host, not yet started.</returns>
    private IHost BuildHost(string serviceName)
    {
        var values = new Dictionary<string, string?>
        {
            [DefaultRegistration.ProviderKey] = "resp",
            ["CoordinationConnection:Password"] = fixture.Password,
            ["CoordinationConnection:CaCertificatesPath"] = fixture.CaCertificatesPath,
            ["CoordinationConnection:Sentinel:ServiceName"] = serviceName,
            ["CoordinationConnection:Sentinel:Password"] = fixture.SentinelPassword,
        };
        foreach (var (index, address) in fixture.SentinelAddresses.Index())
        {
            values[$"CoordinationConnection:Sentinel:Addresses:{index}"] = address;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var settings = new HostApplicationBuilderSettings();
        var builder = Host.CreateEmptyApplicationBuilder(settings);
        builder.Services.AddLogging();
        builder.Services.AddIdentityCoordination(configuration, "openid");
        return builder.Build();
    }

    /// <summary>
    /// Writes records of their own until one is written, since each write fails while no server is the primary.
    /// </summary>
    private static async ValueTask<RecordWriteStatus> WriteUntilAvailableAsync(
        IRecordService records,
        CancellationToken cancellationToken
    )
    {
        var keyspace = new Keyspace("openid", ["end-to-end"]);
        while (true)
        {
            var keyId = Guid.CreateVersion7().ToString("N");
            var key = keyspace.CreateKey("record", keyId);
            var value = "value"u8.ToArray();
            try
            {
                var written = await records.CreateAsync(
                    key,
                    value,
                    RecordLifetime,
                    null,
                    cancellationToken
                );
                return written.Status;
            }
            catch (CoordinationException)
            {
                await Task.Delay(RetryPause, cancellationToken);
            }
        }
    }

    #region AddIdentityCoordination Tests

    [Fact]
    public async Task AddIdentityCoordination_RespPartsWithSentinels_HoldsASessionAndWritesAgainAfterAFailover()
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        using var host = BuildHost(SentinelContainerFixture.ServiceName);
        await host.StartAsync(cancellation.Token);
        var sessionService = host.Services.GetRequiredService<IHostSessionService>();
        await sessionService.WaitForSessionAsync(cancellation.Token);
        var state = sessionService.State;
        var records = host.Services.GetRequiredService<IRecordService>();

        await fixture.KillPrimaryAsync(cancellation.Token);
        var status = await WriteUntilAvailableAsync(records, cancellation.Token);
        await host.StopAsync(cancellation.Token);

        Assert.Equal(HostSessionState.Active, state);
        Assert.Equal(RecordWriteStatus.Written, status);
    }

    [Fact]
    public async Task AddIdentityCoordination_RespPartsWithSentinelsThatNameNoPrimary_SendsThemNoServerCredentials()
    {
        using var cancellation = new CancellationTokenSource(Timeout);
        using var host = BuildHost("unknown");

        await Assert.ThrowsAnyAsync<CoordinationException>(() =>
            host.StartAsync(cancellation.Token)
        );

        Assert.Empty(await fixture.ReadSentinelRefusalsAsync(cancellation.Token));
    }

    #endregion
}
