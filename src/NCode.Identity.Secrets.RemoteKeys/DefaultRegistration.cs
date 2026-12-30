// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using NCode.Registration;
using NCode.Secrets;
using NCode.Secrets.AwsKms;
using NCode.Secrets.AwsKms.Options;
using NCode.Secrets.AzureKeyVault;
using NCode.Secrets.GoogleCloudKms;
using NCode.Secrets.GoogleCloudKms.Options;
using NCode.Secrets.KeyRing;

namespace NCode.Identity.Secrets.RemoteKeys;

/// <summary>
/// Provides the extension methods that register NCode.Secrets' remote key providers and key wrappers on a host's
/// secrets library. They are the one place in NCode.Identity that names the key management services.
/// </summary>
// See ADR-1542.
[PublicAPI]
public static class DefaultRegistration
{
    /// <param name="builder">The secrets-library builder returned by <c>AddSecretsLibrary</c>.</param>
    extension(IServiceBuilder<SecretsLibrary> builder)
    {
        /// <summary>
        /// Registers each remote key provider whose configuration section exists, validated when the host starts: AWS
        /// KMS for <c>SecretProtection:RemoteKeyProviders:AwsKms</c>, Azure Key Vault for
        /// <c>SecretProtection:RemoteKeyProviders:AzureKeyVault</c>, Google Cloud KMS for
        /// <c>SecretProtection:RemoteKeyProviders:GoogleCloudKms</c>, and the key ring, which reaches the keys a TPM or
        /// an HSM holds through the operating system's key stores, for
        /// <c>SecretProtection:RemoteKeyProviders:KeyRing</c>. A host whose configuration holds none of the sections
        /// registers no provider. The AWS KMS and Google Cloud KMS providers are limited to the cloud regions that
        /// <c>KeyResidencyOptions</c> names.
        /// </summary>
        /// <param name="configuration">The <see cref="IConfiguration"/> that may hold the sections.</param>
        /// <returns>The same <c>IServiceBuilder&lt;T&gt;</c> so that calls can be chained.</returns>
        [PublicAPI]
        public IServiceBuilder<SecretsLibrary> AddRemoteKeyProvidersIfConfigured(
            IConfiguration configuration
        )
        {
            ArgumentNullException.ThrowIfNull(builder);
            ArgumentNullException.ThrowIfNull(configuration);

            AddKeyResidency(builder);

            return builder
                .AddAwsKmsRemoteKeyProviderIfConfigured(configuration)
                .AddAzureKeyVaultRemoteKeyProviderIfConfigured(configuration)
                .AddGoogleCloudKmsRemoteKeyProviderIfConfigured(configuration)
                .AddKeyRingRemoteKeyProviderIfConfigured(configuration);
        }

        /// <summary>
        /// Registers the key wrappers of AWS KMS, Azure Key Vault and Google Cloud KMS, each of which NCode.Identity's
        /// secret persistence makes a root key provider that the root or an owner can select. A wrapper does nothing
        /// until it is selected, and no client is created before the first wrap or unwrap. The Azure Key Vault wrapper
        /// reads the host suffixes it allows from <c>SecretProtection:RemoteKeyProviders:AzureKeyVault</c>.
        /// </summary>
        /// <param name="configuration">The <see cref="IConfiguration"/> that may hold the
        /// <c>SecretProtection:RemoteKeyProviders:AzureKeyVault</c> section.</param>
        /// <returns>The same <c>IServiceBuilder&lt;T&gt;</c> so that calls can be chained.</returns>
        [PublicAPI]
        public IServiceBuilder<SecretsLibrary> AddRemoteKeyWrappers(IConfiguration configuration)
        {
            ArgumentNullException.ThrowIfNull(builder);
            ArgumentNullException.ThrowIfNull(configuration);

            return builder
                .AddAwsKmsRemoteKeyWrapper()
                .AddAzureKeyVaultRemoteKeyWrapper(configuration)
                .AddGoogleCloudKmsRemoteKeyWrapper();
        }
    }

    /// <summary>
    /// Limits the remote key providers of AWS KMS and Google Cloud KMS to the cloud regions that the composition names
    /// in <c>KeyResidencyOptions</c>.
    /// </summary>
    /// <param name="builder">The secrets-library builder whose services receive the setup.</param>
    // See ADR-1542 decision 5.
    private static void AddKeyResidency(IServiceBuilder<SecretsLibrary> builder)
    {
        var serviceCollection = builder.ServiceCollection;

        serviceCollection.TryAddEnumerableSingleton<
            IPostConfigureOptions<AwsKmsRemoteKeyProviderOptions>,
            KeyResidencyOptionsSetup
        >();
        serviceCollection.TryAddEnumerableSingleton<
            IPostConfigureOptions<GoogleCloudKmsRemoteKeyProviderOptions>,
            KeyResidencyOptionsSetup
        >();
    }
}
