// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using Microsoft.Extensions.Configuration;
using NCode.Registration;
using NCode.Secrets;
using NCode.Secrets.AwsKms;
using NCode.Secrets.AzureKeyVault;
using NCode.Secrets.GoogleCloudKms;
using NCode.Secrets.KeyRing;

namespace NCode.Identity.Secrets.RemoteKeys;

/// <summary>
/// Provides the extension method that registers NCode.Secrets' remote key providers on a host's secrets library.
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
        /// registers no provider.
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

            return builder
                .AddAwsKmsRemoteKeyProviderIfConfigured(configuration)
                .AddAzureKeyVaultRemoteKeyProviderIfConfigured(configuration)
                .AddGoogleCloudKmsRemoteKeyProviderIfConfigured(configuration)
                .AddKeyRingRemoteKeyProviderIfConfigured(configuration);
        }
    }
}
