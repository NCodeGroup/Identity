// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NCode.Buffers;
using NCode.Identity.OpenId.Accounts.DataContracts;
using NCode.Identity.OpenId.Accounts.Stores;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.OpenId.Persistence.Tenants;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Persistence.Stores;
using NCode.Mediator;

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
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The user name and the password of the account.</returns>
    public static async ValueTask<(string UserName, string Password)> CreateAsync(
        OpenIdHostApplication host,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(host);

        await EnsureTenantPersistedAsync(host, cancellationToken);

        var userName = $"e2e-{Guid.NewGuid():N}";
        var password =
            $"Pw-{BinaryTextEncoding.EncodeToString(RandomNumberGenerator.GetBytes(12), BinaryTextFormat.Base64UrlStrict)}-aA1!";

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

    private static ServiceScopeWithTenant CreateTenantScope(OpenIdHostApplication host) =>
        new(host.Services);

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
            ServerCertificateCustomValidationCallback =
                HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
        };
        using var client = new HttpClient(handler) { BaseAddress = new Uri(host.Origin) };
        using var _ = await client.GetAsync("/oauth2/jwks", cancellationToken);
    }

    /// <summary>
    /// Sets whether every sign-in to the host's static tenant must complete a second factor. A test that sets it sets it
    /// back before it ends, because the tests of the collection share the host.
    /// </summary>
    /// <param name="host">The OpenID Provider's reference host.</param>
    /// <param name="isRequired">Whether every sign-in must complete a second factor.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    public static async ValueTask RequireSecondFactorAsync(
        OpenIdHostApplication host,
        bool isRequired,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(host);

        await EnsureTenantPersistedAsync(host, cancellationToken);

        using (var scope = CreateTenantScope(host))
        {
            var storeManagerFactory =
                scope.ServiceProvider.GetRequiredService<IStoreManagerFactory>();
            await using var storeManager = await storeManagerFactory.CreateAsync(cancellationToken);
            var store = storeManager.GetStore<ITenantStore>();
            var tenantSettings = await store.GetSettingsAsync(TenantId, cancellationToken);

            var settings =
                tenantSettings.Value.ValueKind == JsonValueKind.Object
                    ? JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(
                        tenantSettings.Value
                    ) ?? []
                    : [];
            settings[OpenIdSettingNames.MfaRequired] = JsonSerializer.SerializeToElement(
                isRequired
            );

            tenantSettings.Value = JsonSerializer.SerializeToElement(settings);
            await store.UpdateSettingsAsync(tenantSettings, cancellationToken);
            await storeManager.SaveChangesAsync(cancellationToken);
        }

        // The announcement evicts the cached tenant, so the next request reads the setting.
        await using var announceScope = host.Services.CreateAsyncScope();
        var mediator = announceScope.ServiceProvider.GetRequiredService<IMediator>();
        await mediator.SendAsync(
            new TenantChangedCommand(TenantId, SettingsChanged: true),
            cancellationToken
        );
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
