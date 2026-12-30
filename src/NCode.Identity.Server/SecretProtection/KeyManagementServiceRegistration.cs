// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Configuration;
using NCode.Identity.Secrets.RemoteKeys;

namespace NCode.Identity.Server.SecretProtection;

/// <summary>
/// Registers the key management services: the key wrappers of AWS KMS, Azure Key Vault and Google Cloud KMS, and each
/// remote key provider whose configuration section exists.
/// </summary>
// See ADR-1542.
internal static class KeyManagementServiceRegistration
{
    /// <summary>
    /// Registers the AWS KMS, Azure Key Vault and Google Cloud KMS key wrappers and the remote key providers. Each key
    /// wrapper is inert until <c>SecretProtection:RootKeyProvider</c> or an owner selects it, and each remote key
    /// provider, AWS KMS, Azure Key Vault, Google Cloud KMS and the key ring of the operating system's key stores, is
    /// registered when its <c>SecretProtection:RemoteKeyProviders:&lt;Provider&gt;</c> section exists. The cell's key
    /// residency applies to both roles: the root key adapter checks a wrapper's keys, and the AWS and Google providers
    /// are limited to the same regions.
    /// </summary>
    /// <param name="builder">The <see cref="IIdentityServerBuilder"/> whose services are configured.</param>
    /// <param name="configuration">The <see cref="IConfiguration"/> that holds the <c>SecretProtection</c>
    /// section.</param>
    public static void AddKeyManagementServices(
        IIdentityServerBuilder builder,
        IConfiguration configuration
    )
    {
        builder
            .SecretsLibraryBuilder.AddRemoteKeyWrappers(configuration)
            .AddRemoteKeyProvidersIfConfigured(configuration);
    }
}
