// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NCode.Buffers;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Accounts.Stores;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.OpenId.Persistence.Tenants;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.OpenId.Teams;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.Frontend.EndToEnd.Tests.Infrastructure;

/// <summary>
/// Creates the local accounts that the end-to-end suite signs in with, through the services of the OpenID Provider's
/// reference host.
/// </summary>
public static class EndToEndAccounts
{
    /// <summary>The identifier of the host's static single tenant.</summary>
    private const string TenantId = "default";

    /// <summary>
    /// Creates a local account with a unique user name and password in the <c>local</c> connection of the host's static
    /// single tenant.
    /// </summary>
    /// <param name="host">The OpenID Provider's reference host.</param>
    /// <param name="requiresSecondFactor">
    /// Whether the tenant requires a second factor, which it reads when it is first served, so it must be the first
    /// call on a host.
    /// </param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The user name and the password of the account.</returns>
    public static async ValueTask<(string UserName, string Password)> CreateAsync(
        OpenIdHostApplication host,
        bool requiresSecondFactor,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(host);

        if (requiresSecondFactor)
            await SeedTenantSettingsAsync(host, cancellationToken);

        await EnsureTenantPersistedAsync(host, cancellationToken);

        var userName = $"e2e-{Guid.NewGuid():N}";
        var password = $"Pw-{BinaryTextEncoding.EncodeToString(RandomNumberGenerator.GetBytes(12), BinaryTextFormat.Base64UrlStrict)}-aA1!";

        using var scope = CreateTenantScope(host);
        var serviceProvider = scope.ServiceProvider;
        var storeManagerFactory = serviceProvider.GetRequiredService<IStoreManagerFactory>();
        await using var storeManager = await storeManagerFactory.CreateAsync(cancellationToken);
        var connection =
            await storeManager
                .GetStore<IConnectionStore>()
                .GetByNameOrDefaultAsync(ConnectionDefaults.Name, cancellationToken)
            ?? throw new InvalidOperationException("The tenant has no 'local' connection.");
        var store = serviceProvider
            .GetRequiredService<LocalAccountStoreCatalog>()
            .GetStore(storeManager, connection);

        // The store hashes the credential and generates the security stamp internally.
        await store.AddAsync(
            new PersistedLocalAccount
            {
                TenantId = TenantId,
                ConnectionId = connection.ConnectionId,
                LocalAccountId = Guid.NewGuid().ToString("N"),
                UserName = userName,
                DisplayName = userName,
                Email = null,
                EmailVerified = false,
                IsEnabled = true,
                Claims = [],
                ConcurrencyToken = string.Empty,
            },
            SecureEncoding.UTF8.GetBytes(password),
            cancellationToken
        );
        await storeManager.SaveChangesAsync(cancellationToken);

        return (userName, password);
    }

    private static ServiceScopeWithTenant CreateTenantScope(OpenIdHostApplication host) => new(host.Services);

    // Sends a first request to the tenant, which forces the static tenant provider to persist the tenant entity that
    // the stores require as a foreign key.
    private static async ValueTask EnsureTenantPersistedAsync(
        OpenIdHostApplication host,
        CancellationToken cancellationToken
    )
    {
        // The suite's certificate is self-signed and only this loopback request trusts it.
        using var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
        };
        using var client = new HttpClient(handler) { BaseAddress = new Uri(host.Origin) };
        using var _ = await client.GetAsync("/oauth2/jwks", cancellationToken);
    }

    // Persists the tenant with the setting, as the tenant reads its settings when it is first served.
    private static async ValueTask SeedTenantSettingsAsync(
        OpenIdHostApplication host,
        CancellationToken cancellationToken
    )
    {
        using var scope = host.Services.CreateScope();
        var serviceProvider = scope.ServiceProvider;
        var storeManagerFactory = serviceProvider.GetRequiredService<IStoreManagerFactory>();
        await using var storeManager = await storeManagerFactory.CreateAsync(cancellationToken);
        var tenantStore = storeManager.GetStore<ITenantStore>();
        if (await tenantStore.GetOrDefaultAsync(TenantId, cancellationToken) is not null)
        {
            throw new InvalidOperationException(
                "The tenant is already persisted, so it may already be served with its earlier settings."
            );
        }

        const string teamId = "default";
        await serviceProvider
            .GetRequiredService<ITeamProvisioner>()
            .EnsureCreatedAsync(teamId, teamId, cancellationToken);

        var tenant = new PersistedTenant
        {
            TenantId = TenantId,
            ConcurrencyToken = string.Empty,
            TeamId = teamId,
            Issuer = host.Origin,
            MtlsEndpointAliasAuthority = null,
            IsDisabled = false,
            DisplayName = TenantId,
            Settings = new PersistedTenantSettings
            {
                TenantId = TenantId,
                ConcurrencyToken = string.Empty,
                Value = JsonSerializer.SerializeToElement(
                    new Dictionary<string, object> { [OpenIdSettingNames.MfaRequired] = true }
                ),
            },
            Secrets = new PersistedTenantSecrets
            {
                TenantId = TenantId,
                ConcurrencyToken = string.Empty,
                Value = [],
            },
        };
        await tenantStore.AddAsync(tenant, cancellationToken);
        await storeManager.SaveChangesAsync(cancellationToken);
    }

    private sealed class ServiceScopeWithTenant : IServiceScope
    {
        private IServiceScope InnerScope { get; }

        private IDisposable TenantScope { get; }

        public ServiceScopeWithTenant(IServiceProvider services)
        {
            InnerScope = services.CreateScope();
            TenantScope = InnerScope
                .ServiceProvider.GetRequiredService<IAmbientTenantAccessor>()
                .BeginScope(TenantId);
        }

        public IServiceProvider ServiceProvider => InnerScope.ServiceProvider;

        public void Dispose()
        {
            TenantScope.Dispose();
            InnerScope.Dispose();
        }
    }
}
