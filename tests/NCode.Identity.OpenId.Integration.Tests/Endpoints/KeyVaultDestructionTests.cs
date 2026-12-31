// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.Dispatch;
using NCode.Identity.OpenId.Integration.Tests.Infrastructure;
using NCode.Identity.OpenId.SecretProtection;
using NCode.Identity.Secrets.Persistence.Auditing;
using NCode.Secrets.RemoteKeys;
using Xunit;

namespace NCode.Identity.OpenId.Integration.Tests.Endpoints;

/// <summary>
/// Drives a host that creates keys in Azure Key Vault through NCode.Secrets' provider: destroying the last enabled
/// version of a key deletes the key, so nothing is left to sweep, and a key holds a bounded number of versions.
/// </summary>
// See ADR-1478.
// See NCodeGroup/Secrets ADR-1733: https://github.com/NCodeGroup/Secrets/blob/v2.0.1/docs/decisions/1733-the-azure-key-vault-provider-deletes-a-key-recoverably-once-its-last-version-is-disabled-and-starts-a-fresh-key-past-a-version-bound.md
public class KeyVaultDestructionTests : IAsyncLifetime
{
    private const string SecretsPath = $"/api/tenants/{HostApplicationFactory.TenantId}/secrets";

    private const int MaxKeyVersions = 2;

    // Every key is older than the sweep's grace period, so the grace period keeps none of them from a sweep.
    private KeyVaultHttpMessageHandler Vault { get; } = new(DateTimeOffset.UtcNow.AddDays(-2));

    private RecordingAuditEventHandler Recorder { get; } = new();

    private KeyVaultApplicationFactory Factory { get; }

    public KeyVaultDestructionTests()
    {
        Factory = new KeyVaultApplicationFactory(Vault, Recorder, MaxKeyVersions);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await Factory.DisposeAsync();
        Vault.Dispose();
    }

    #region DeleteSecret Tests

    [Fact]
    public async Task DeleteSecret_WhenItsKeyVersionIsTheLastEnabled_DeletesTheKeyAndLeavesNoneToSweep()
    {
        using var client = await Factory.CreateAdministratorClientAsync(CancellationToken.None);
        var secretId = await CreateSecretAsync(client, CancellationToken.None);
        var name = Assert.Single(Vault.KeyNames);

        await DeleteSecretAsync(client, secretId, CancellationToken.None);

        Assert.Empty(Vault.KeyNames);
        Assert.Equal([name], Vault.DeletedKeyNames);

        await SweepAsync(CancellationToken.None);

        Assert.Empty(Recorder.Events.OfType<RemoteKeyAuditEvent>());
    }

    [Fact]
    public async Task DeleteSecret_WhenAnotherKeyVersionIsEnabled_DisablesItsVersionAndKeepsTheKey()
    {
        using var client = await Factory.CreateAdministratorClientAsync(CancellationToken.None);
        var secretId = await CreateSecretAsync(client, CancellationToken.None);
        await CreateSecretAsync(client, CancellationToken.None);
        var name = Assert.Single(Vault.KeyNames);
        Assert.Equal([true, true], Vault.GetVersionStates(name));

        await DeleteSecretAsync(client, secretId, CancellationToken.None);

        Assert.Equal([false, true], Vault.GetVersionStates(name));
        Assert.Empty(Vault.DeletedKeyNames);
    }

    #endregion

    #region PostRemoteSecret Tests

    [Fact]
    public async Task PostRemoteSecret_WhenTheKeyHoldsTheMostVersions_CreatesTheNextKeyUnderAFreshName()
    {
        using var client = await Factory.CreateAdministratorClientAsync(CancellationToken.None);
        await CreateSecretAsync(client, CancellationToken.None);
        await CreateSecretAsync(client, CancellationToken.None);
        var name = Assert.Single(Vault.KeyNames);

        await CreateSecretAsync(client, CancellationToken.None);

        Assert.Equal([name, $"{name}-2"], Vault.KeyNames);
        Assert.Equal([true, true], Vault.GetVersionStates(name));
        Assert.Equal([true], Vault.GetVersionStates($"{name}-2"));
    }

    [Fact]
    public async Task PostRemoteSecret_WhenADeletedKeyHoldsTheName_CreatesTheNextKeyUnderAFreshName()
    {
        using var client = await Factory.CreateAdministratorClientAsync(CancellationToken.None);
        var secretId = await CreateSecretAsync(client, CancellationToken.None);
        await DeleteSecretAsync(client, secretId, CancellationToken.None);
        var name = Assert.Single(Vault.DeletedKeyNames);

        await CreateSecretAsync(client, CancellationToken.None);

        Assert.Equal([$"{name}-2"], Vault.KeyNames);
    }

    #endregion

    #region Sweep Tests

    [Fact]
    public async Task Sweep_WhenNoSecretNamesTheLastEnabledVersion_DeletesTheKeyAndAuditsItOnce()
    {
        using var client = await Factory.CreateAdministratorClientAsync(CancellationToken.None);
        await CreateSecretAsync(client, CancellationToken.None);
        var named = Assert.Single(Vault.KeyNames);
        var orphan = await CreateOrphanAsync(CancellationToken.None);

        await SweepAsync(CancellationToken.None);
        await SweepAsync(CancellationToken.None);

        Assert.Equal([named], Vault.KeyNames);
        Assert.Single(Vault.DeletedKeyNames);
        var auditEvent = Assert.Single(Recorder.Events.OfType<RemoteKeyAuditEvent>());
        Assert.Equal(orphan, auditEvent.KeyId);
        Assert.Equal(RemoteKeyChanges.Destroyed, auditEvent.Change);
        Assert.Equal(RemoteKeyChangeReasons.Orphaned, auditEvent.Reason);
    }

    #endregion

    // Creates a signing key of the tenant in the vault through the management API and returns its secret's identifier.
    // The tenant's successive keys for one algorithm share one group, so they are versions of one key of the vault
    // until that key holds the most versions it may or is deleted.
    private async ValueTask<string> CreateSecretAsync(
        HttpClient client,
        CancellationToken cancellationToken
    )
    {
        var now = Factory.Services.GetRequiredService<TimeProvider>().GetUtcNow();
        using var response = await client.PostAsJsonAsync(
            $"{SecretsPath}/remote",
            new
            {
                remoteKeyProvider = RemoteKeyProviderNames.AzureKeyVault,
                secretType = "ecc",
                keySizeBits = 256,
                algorithm = "ES256",
                expiresWhen = now.AddYears(1),
            },
            cancellationToken
        );
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.Created, body);

        return JsonElement.Parse(body).GetProperty("secretId").GetString() ?? string.Empty;
    }

    private static async ValueTask DeleteSecretAsync(
        HttpClient client,
        string secretId,
        CancellationToken cancellationToken
    )
    {
        using var response = await client.DeleteAsync(
            $"{SecretsPath}/{secretId}",
            cancellationToken
        );
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.NoContent, body);
    }

    // Creates a key of the host's cell that no stored secret names, as a creation whose commit was lost leaves one, and
    // returns its identifier.
    private async ValueTask<string> CreateOrphanAsync(CancellationToken cancellationToken)
    {
        var serviceCatalog = Factory.Services.GetRequiredService<IRemoteKeyServiceCatalog>();
        Assert.True(
            serviceCatalog.TryGet<IRemoteKeyManager>(
                RemoteKeyProviderNames.AzureKeyVault,
                out var provider
            )
        );
        var descriptorCatalog = Factory.Services.GetRequiredService<IRemoteKeyDescriptorCatalog>();
        var algorithm = descriptorCatalog.Algorithms.Single(row =>
            row.Provider == RemoteKeyProviderNames.AzureKeyVault && row.Algorithm == "ES256"
        );

        var result = await provider.CreateKeyAsync(
            new RemoteKeyCreationRequest
            {
                OwnerId = HostApplicationFactory.TenantId,
                SecretId = "orphan",
                Algorithm = algorithm,
                GroupName = "ncid-orphan",
                Deployment = KeyVaultApplicationFactory.CellName,
            },
            cancellationToken
        );
        return result.KeyId;
    }

    private async ValueTask SweepAsync(CancellationToken cancellationToken)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<
            IDispatchJobHandler<RemoteKeySweepJob>
        >();
        await handler.HandleAsync(
            new RemoteKeySweepJob { Provider = RemoteKeyProviderNames.AzureKeyVault },
            new DispatchContext
            {
                DispatchId = Guid.NewGuid(),
                Attempt = 1,
                MaxAttempts = 1,
            },
            cancellationToken
        );
    }
}
