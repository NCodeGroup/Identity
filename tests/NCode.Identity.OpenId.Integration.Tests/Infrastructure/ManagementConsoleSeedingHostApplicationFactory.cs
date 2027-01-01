// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;

namespace NCode.Identity.OpenId.Integration.Tests.Infrastructure;

/// <summary>
/// A <see cref="HostApplicationFactory"/> that seeds the developer clients of the host's Development overlay, with the
/// public key set of the management console's client supplied the way the local-development orchestration supplies it,
/// so the console can log in through the host, and the developer administrator when its password is given.
/// </summary>
/// <param name="consoleClientJwks">The JSON text of the console client's public JSON Web Key Set.</param>
/// <param name="adminPassword">The password of the developer administrator, or <see langword="null"/> to seed
/// none.</param>
public sealed class ManagementConsoleSeedingHostApplicationFactory(
    string consoleClientJwks,
    string? adminPassword = null
) : HostApplicationFactory
{
    /// <inheritdoc />
    protected override bool SeedsDeveloperClients => true;

    /// <inheritdoc />
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        var settings = new Dictionary<string, string?>
        {
            ["DeveloperInteractiveSeed:BffClients:0:Jwks"] = consoleClientJwks,
        };
        if (adminPassword is not null)
            settings["DeveloperInteractiveSeed:AdminPassword"] = adminPassword;

        builder.ConfigureAppConfiguration(configurationBuilder =>
            configurationBuilder.AddInMemoryCollection(settings)
        );
    }
}
