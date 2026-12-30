// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NCode.Identity.Server;
using NCode.Secrets.AwsKms.Options;
using NCode.Secrets.GoogleCloudKms.Options;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests;

/// <summary>
/// Proves that the identity server's configuration registers the key management service adapters and scopes them to its
/// cell, whichever host composes the server with them: a KMS remote key provider allows only the cell's cloud regions.
/// </summary>
// See ADR-1235.
public class CellScopeCompositionTests
{
    // Every test composes the server for the same control-plane cell, which spans one cloud region.
    private static IConfiguration CreateConfiguration(
        params IEnumerable<(string Key, string? Value)> values
    ) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Cell:Name"] = "cell-a",
                    ["Cell:Region"] = "region-a",
                    ["Cell:IsControlPlane"] = "true",
                    ["Cell:CloudRegions:0"] = "eu-west-1",
                }
            )
            .AddInMemoryCollection(values.Select(x => KeyValuePair.Create(x.Key, x.Value)))
            .Build();

    #region AddConfiguration Tests

    [Fact]
    public async Task AddConfiguration_WhenTheAwsKmsRemoteKeyProviderIsConfigured_LimitsItToTheCellsCloudRegions()
    {
        var configuration = CreateConfiguration(
            ("SecretProtection:RemoteKeyProviders:AwsKms:TagPrefix", "ncode-identity")
        );
        var serviceCollection = new ServiceCollection();
        var identityServer = serviceCollection.AddIdentityServer();
        identityServer.AddConfiguration(configuration);

        await using var serviceProvider = serviceCollection.BuildServiceProvider();
        var options = serviceProvider
            .GetRequiredService<IOptions<AwsKmsRemoteKeyProviderOptions>>()
            .Value;

        Assert.Equal(["eu-west-1"], options.AllowedRegions);
    }

    [Fact]
    public async Task AddConfiguration_WhenTheGoogleCloudKmsRemoteKeyProviderIsConfigured_LimitsItToTheCellsCloudRegions()
    {
        var configuration = CreateConfiguration(
            ("SecretProtection:RemoteKeyProviders:GoogleCloudKms:HardwareProtected", "true")
        );
        var serviceCollection = new ServiceCollection();
        var identityServer = serviceCollection.AddIdentityServer();
        identityServer.AddConfiguration(configuration);

        await using var serviceProvider = serviceCollection.BuildServiceProvider();
        var options = serviceProvider
            .GetRequiredService<IOptions<GoogleCloudKmsRemoteKeyProviderOptions>>()
            .Value;

        Assert.Equal(["eu-west-1"], options.AllowedLocations);
    }

    #endregion
}
