// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NCode.Identity.Secrets.Options;
using NCode.Secrets;
using NCode.Secrets.AwsKms.Options;
using NCode.Secrets.GoogleCloudKms.Options;
using NCode.Secrets.RemoteKeys;
using Xunit;

namespace NCode.Identity.Secrets.RemoteKeys;

public sealed class DefaultRegistrationTests
{
    private static Dictionary<string, string?> AwsKmsSection { get; } =
        new() { ["SecretProtection:RemoteKeyProviders:AwsKms:TagPrefix"] = "ncode-identity" };

    private static Dictionary<string, string?> AzureKeyVaultSection { get; } =
        new()
        {
            ["SecretProtection:RemoteKeyProviders:AzureKeyVault:TagPrefix"] = "ncode-identity",
        };

    private static Dictionary<string, string?> GoogleCloudKmsSection { get; } =
        new()
        {
            ["SecretProtection:RemoteKeyProviders:GoogleCloudKms:LabelPrefix"] = "ncode-identity",
        };

    private static Dictionary<string, string?> KeyRingSection { get; } =
        new()
        {
            ["SecretProtection:RemoteKeyProviders:KeyRing:Stores:tpm:Provider"] = "tpm2",
            ["SecretProtection:RemoteKeyProviders:KeyRing:Stores:tpm:KeyUriTemplate"] =
                "handle:{key}",
        };

    // Registers the providers over the sections and returns the names of the provider types the registration added.
    private static string[] RegisterProviders(params Dictionary<string, string?>[] sections)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(sections.SelectMany(section => section))
            .Build();
        var serviceCollection = new ServiceCollection();
        var secretsLibrary = serviceCollection.AddSecretsLibrary();
        var before = serviceCollection.Count;

        secretsLibrary.AddRemoteKeyProvidersIfConfigured(configuration);

        return
        [
            .. serviceCollection
                .Skip(before)
                .Where(descriptor => descriptor.ServiceType == typeof(IRemoteKeyService))
                .Select(descriptor => descriptor.ImplementationType?.Name ?? string.Empty)
                .Order(StringComparer.Ordinal),
        ];
    }

    #region AddRemoteKeyProvidersIfConfigured Tests

    [Fact]
    public void AddRemoteKeyProvidersIfConfigured_WithoutASection_RegistersNoProvider()
    {
        var providers = RegisterProviders();

        Assert.Empty(providers);
    }

    [Fact]
    public void AddRemoteKeyProvidersIfConfigured_WithEverySection_RegistersEveryProvider()
    {
        var providers = RegisterProviders(
            AwsKmsSection,
            AzureKeyVaultSection,
            GoogleCloudKmsSection,
            KeyRingSection
        );

        Assert.Equal(
            [
                "AwsKmsRemoteKeyProvider",
                "AzureKeyVaultRemoteKeyProvider",
                "GoogleCloudKmsRemoteKeyProvider",
                "KeyRingRemoteKeyProvider",
            ],
            providers
        );
    }

    [Fact]
    public void AddRemoteKeyProvidersIfConfigured_WithTheKeyRingSection_RegistersTheKeyRingAlone()
    {
        var providers = RegisterProviders(KeyRingSection);

        Assert.Equal(["KeyRingRemoteKeyProvider"], providers);
    }

    [Fact]
    public void AddRemoteKeyProvidersIfConfigured_WithTheAwsKmsSection_RegistersAwsKmsAlone()
    {
        var providers = RegisterProviders(AwsKmsSection);

        Assert.Equal(["AwsKmsRemoteKeyProvider"], providers);
    }

    [Fact]
    public async Task AddRemoteKeyProvidersIfConfigured_WithKeyResidency_LimitsTheAwsKmsAndGoogleCloudKmsProviders()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(AwsKmsSection.Concat(GoogleCloudKmsSection))
            .Build();
        var serviceCollection = new ServiceCollection();
        serviceCollection.Configure<KeyResidencyOptions>(options =>
            options.CloudRegions = ["us-east-1"]
        );
        serviceCollection.AddSecretsLibrary().AddRemoteKeyProvidersIfConfigured(configuration);
        await using var serviceProvider = serviceCollection.BuildServiceProvider();

        var awsKmsOptions = serviceProvider
            .GetRequiredService<IOptions<AwsKmsRemoteKeyProviderOptions>>()
            .Value;
        var googleCloudKmsOptions = serviceProvider
            .GetRequiredService<IOptions<GoogleCloudKmsRemoteKeyProviderOptions>>()
            .Value;

        Assert.Equal(["us-east-1"], awsKmsOptions.AllowedRegions);
        Assert.Equal(["us-east-1"], googleCloudKmsOptions.AllowedLocations);
    }

    #endregion

    #region AddRemoteKeyWrappers Tests

    [Fact]
    public void AddRemoteKeyWrappers_WithoutASection_RegistersTheThreeKeyWrappers()
    {
        var configuration = new ConfigurationBuilder().Build();
        var serviceCollection = new ServiceCollection();
        var secretsLibrary = serviceCollection.AddSecretsLibrary();
        var before = serviceCollection.Count;

        secretsLibrary.AddRemoteKeyWrappers(configuration);

        string[] wrappers =
        [
            .. serviceCollection
                .Skip(before)
                .Where(descriptor => descriptor.ServiceType == typeof(IRemoteKeyService))
                .Select(descriptor => descriptor.ImplementationType?.Name ?? string.Empty)
                .Order(StringComparer.Ordinal),
        ];
        Assert.Equal(
            [
                "AwsKmsRemoteKeyWrapper",
                "AzureKeyVaultRemoteKeyWrapper",
                "GoogleCloudKmsRemoteKeyWrapper",
            ],
            wrappers
        );
    }

    [Fact]
    public async Task AddRemoteKeyWrappers_TheCatalog_HoldsAWrapperForEachCloudService()
    {
        var configuration = new ConfigurationBuilder().Build();
        var serviceCollection = new ServiceCollection();
        serviceCollection.AddSecretsLibrary().AddRemoteKeyWrappers(configuration);
        await using var serviceProvider = serviceCollection.BuildServiceProvider();
        var catalog = serviceProvider.GetRequiredService<IRemoteKeyServiceCatalog>();

        Assert.True(catalog.TryGet<IRemoteKeyWrapper>(RemoteKeyProviderNames.AwsKms, out _));
        Assert.True(catalog.TryGet<IRemoteKeyWrapper>(RemoteKeyProviderNames.AzureKeyVault, out _));
        Assert.True(
            catalog.TryGet<IRemoteKeyWrapper>(RemoteKeyProviderNames.GoogleCloudKms, out _)
        );
        Assert.False(catalog.TryGet<IRemoteKeyManager>(RemoteKeyProviderNames.AwsKms, out _));
    }

    #endregion
}
