// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.Events;
using NCode.Identity.Events.Audit;

namespace NCode.Identity.OpenId.Integration.Tests.Infrastructure;

/// <summary>
/// A <see cref="BootstrapAdminApplicationFactory"/> whose host creates remote keys through NCode.Secrets' Azure Key
/// Vault provider in a <see cref="KeyVaultHttpMessageHandler"/>. The host runs in the cell <see cref="CellName"/> and
/// does not sweep by itself, so a test runs each sweep. Its tenants keep the keys they provision local.
/// </summary>
/// <param name="vault">The vault that holds the keys.</param>
/// <param name="recorder">The handler that records the host's audit events.</param>
/// <param name="maxKeyVersions">The number of versions that one key of the vault may hold.</param>
public sealed class KeyVaultApplicationFactory(
    KeyVaultHttpMessageHandler vault,
    RecordingAuditEventHandler recorder,
    int maxKeyVersions
)
    : BootstrapAdminApplicationFactory(
        new Dictionary<string, string?>
        {
            ["Cell:Name"] = CellName,
            ["SecretProtection:RemoteKeys:SweepEnabled"] = "false",
        }
    )
{
    /// <summary>
    /// The name of the host's cell, which tags every key the host creates.
    /// </summary>
    public const string CellName = "integration";

    private const string SectionName = "SecretProtection:RemoteKeyProviders:AzureKeyVault";

    /// <inheritdoc />
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        // The host registers the provider when its section exists while it registers its services, so the section is a
        // host setting; a configuration overlay arrives only when the host builds.
        builder.UseSetting($"{SectionName}:VaultUri", KeyVaultHttpMessageHandler.VaultUri);
        builder.UseSetting($"{SectionName}:TagPrefix", "ncode-identity");
        builder.UseSetting($"{SectionName}:MaxKeyVersions", $"{maxKeyVersions}");

        builder.ConfigureServices(serviceCollection =>
        {
            serviceCollection.AddSingleton<IEventHandler<IAuditEvent>>(recorder);
            serviceCollection.AddSingleton(
                KeyVaultClientFactoryProxy.FactoryType,
                KeyVaultClientFactoryProxy.Create(vault)
            );
        });
    }
}
