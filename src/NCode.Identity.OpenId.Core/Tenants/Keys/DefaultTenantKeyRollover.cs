// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.Cryptography;
using NCode.Identity.Events.Audit;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.Secrets.Persistence;
using NCode.Identity.Secrets.Persistence.DataContracts;
using NCode.Identity.Secrets.Persistence.Protection;
using NCode.Secrets;
using NCode.Secrets.KeyMaterial;
using NCode.Secrets.RemoteKeys;

namespace NCode.Identity.OpenId.Tenants.Keys;

/// <summary>
/// Provides the default implementation of <see cref="ITenantKeyRollover"/>. A generated key is protected under the
/// tenant's master key, which is loaded only when a local key is generated, and carries the manager its generation
/// names as the manager of its lifecycle; a key whose specification names a remote key provider is created in that
/// provider's key management service instead, and no master key is loaded for it. An activated, retired or extended key
/// keeps its material and changes only the instants of its lifecycle, which stay in order or the change is refused; a
/// removed key leaves the store and is reported in the result, and the rollover destroys only a remote key it generated
/// when a later change of the same plan fails, before the failure propagates. Each change to a key is applied to the
/// key as the changes before it left it, so a plan that activates and extends one key keeps both. The keys of one of
/// the tenant's resource servers are applied the same way through the resource server store, and are protected under
/// the tenant's master key, as the management API protects them. Every change is described by a
/// <see cref="TenantKeyAuditEvent"/> with the <c>system</c> actor, because the server made it on its own, which the
/// caller publishes once its unit of work has committed; the audit event is the one record of the change, so nothing is
/// logged for a change the commit may yet discard.
/// </summary>
// See ADR-1404.
internal sealed class DefaultTenantKeyRollover(
    ISecretGenerator secretGenerator,
    ISecretProtectorProvider secretProtectorProvider,
    ICryptoService cryptoService,
    IRemoteSecretDestroyer remoteSecretDestroyer
) : ITenantKeyRollover
{
    private ISecretGenerator SecretGenerator { get; } = secretGenerator;
    private ISecretProtectorProvider SecretProtectorProvider { get; } = secretProtectorProvider;
    private ICryptoService CryptoService { get; } = cryptoService;
    private IRemoteSecretDestroyer RemoteSecretDestroyer { get; } = remoteSecretDestroyer;

    /// <inheritdoc />
    public async ValueTask<TenantKeyRolloverResult> ApplyAsync(
        ITenantStore tenantStore,
        string tenantId,
        IReadOnlyCollection<PersistedSecret> held,
        TenantKeyRolloverPlan plan,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(tenantStore);
        ArgumentNullException.ThrowIfNull(tenantId);

        return await ApplyCoreAsync(
            tenantId,
            null,
            held,
            plan,
            (secret, token) => tenantStore.AddSecretAsync(tenantId, secret, token),
            (secret, token) => tenantStore.UpdateSecretAsync(tenantId, secret, token),
            (secretId, token) => tenantStore.RemoveSecretAsync(tenantId, secretId, token),
            cancellationToken
        );
    }

    /// <inheritdoc />
    public async ValueTask<TenantKeyRolloverResult> ApplyToResourceServerAsync(
        IResourceServerStore resourceServerStore,
        string tenantId,
        string resourceServerId,
        IReadOnlyCollection<PersistedSecret> held,
        TenantKeyRolloverPlan plan,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(resourceServerStore);
        ArgumentNullException.ThrowIfNull(tenantId);
        ArgumentNullException.ThrowIfNull(resourceServerId);

        return await ApplyCoreAsync(
            tenantId,
            resourceServerId,
            held,
            plan,
            (secret, token) => resourceServerStore.AddSecretAsync(resourceServerId, secret, token),
            (secret, token) =>
                resourceServerStore.UpdateSecretAsync(resourceServerId, secret, token),
            (secretId, token) =>
                resourceServerStore.RemoveSecretAsync(resourceServerId, secretId, token),
            cancellationToken
        );
    }

    /// <summary>
    /// Applies a plan to the keys of one owner and audits each change.
    /// </summary>
    /// <param name="tenantId">The identifier of the tenant that holds the keys.</param>
    /// <param name="resourceServerId">
    /// The identifier of the resource server that holds the keys, or <see langword="null"/> for the tenant's own keys.
    /// </param>
    /// <param name="held">The keys the owner holds.</param>
    /// <param name="plan">The plan to apply.</param>
    /// <param name="addSecretAsync">Adds a generated key to the owner's store.</param>
    /// <param name="updateSecretAsync">Updates a key in the owner's store.</param>
    /// <param name="removeSecretAsync">Removes a key from the owner's store and reports whether it existed.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The outcome of the changes the plan made.</returns>
    private async ValueTask<TenantKeyRolloverResult> ApplyCoreAsync(
        string tenantId,
        string? resourceServerId,
        IReadOnlyCollection<PersistedSecret> held,
        TenantKeyRolloverPlan plan,
        Func<PersistedSecret, CancellationToken, ValueTask> addSecretAsync,
        Func<PersistedSecret, CancellationToken, ValueTask> updateSecretAsync,
        Func<string, CancellationToken, ValueTask<bool>> removeSecretAsync,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(held);
        ArgumentNullException.ThrowIfNull(plan);

        // The keys as the changes so far left them: a later change to a key starts from the earlier one, so an
        // extension written after an activation keeps the activation.
        var secrets = new Dictionary<string, PersistedSecret>(StringComparer.Ordinal);
        foreach (var secret in held)
        {
            secrets[secret.SecretId] = secret;
        }

        var auditEvents = new List<TenantKeyAuditEvent>();
        var removedSecrets = new List<PersistedSecret>();

        foreach (var removal in plan.Removals)
        {
            var removed = secrets[removal.SecretId];
            await removeSecretAsync(removed.SecretId, cancellationToken);
            secrets.Remove(removed.SecretId);
            removedSecrets.Add(removed);
            var auditEvent = CreateAuditEvent(
                tenantId,
                resourceServerId,
                removed,
                TenantKeyChanges.Removed,
                TenantKeyChangeReasons.Expired,
                plan.Now
            );
            auditEvents.Add(auditEvent);
        }

        foreach (var retirement in plan.Retirements)
        {
            var retired = WithLifecycle(
                secrets[retirement.Secret.SecretId],
                retirement.ActivatesWhen,
                retirement.RetiresWhen,
                retirement.ExpiresWhen
            );
            await updateSecretAsync(retired, cancellationToken);
            secrets[retired.SecretId] = retired;
            var auditEvent = CreateAuditEvent(
                tenantId,
                resourceServerId,
                retired,
                TenantKeyChanges.Retired,
                retirement.Reason,
                plan.Now
            );
            auditEvents.Add(auditEvent);
        }

        foreach (var activation in plan.Activations)
        {
            var current = secrets[activation.Secret.SecretId];
            var activated = WithLifecycle(
                current,
                activation.ActivatesWhen,
                current.RetiresWhen,
                current.ExpiresWhen
            );
            await updateSecretAsync(activated, cancellationToken);
            secrets[activated.SecretId] = activated;
            var auditEvent = CreateAuditEvent(
                tenantId,
                resourceServerId,
                activated,
                TenantKeyChanges.Activated,
                TenantKeyChangeReasons.NoActiveKey,
                plan.Now
            );
            auditEvents.Add(auditEvent);
        }

        foreach (var extension in plan.Extensions)
        {
            var current = secrets[extension.Secret.SecretId];
            var extended = WithLifecycle(
                current,
                current.ActivatesWhen,
                current.RetiresWhen,
                extension.ExpiresWhen
            );
            await updateSecretAsync(extended, cancellationToken);
            secrets[extended.SecretId] = extended;
            var auditEvent = CreateAuditEvent(
                tenantId,
                resourceServerId,
                extended,
                TenantKeyChanges.Extended,
                TenantKeyChangeReasons.RetirementGraceRaised,
                plan.Now
            );
            auditEvents.Add(auditEvent);
        }

        // The tenant's master key is loaded only when a local key has to be generated, so a pass that generates
        // nothing, or only remote keys, never touches the master key ring.
        ISecretProtector? protector = null;
        var generatedRemoteSecrets = new List<PersistedSecret>();
        var generatedSecrets = new List<PersistedSecret>();
        try
        {
            foreach (var generation in plan.Generations)
            {
                PersistedSecret generated;
                if (generation.Specification.RemoteKeyProvider is { } provider)
                {
                    generated = await GenerateRemoteAsync(
                        tenantId,
                        provider,
                        generation,
                        plan.Now,
                        cancellationToken
                    );
                    generatedRemoteSecrets.Add(generated);
                }
                else
                {
                    if (protector is null)
                    {
                        var owner = SecretOwner.ForTenant(tenantId);
                        protector = await SecretProtectorProvider.GetProtectorAsync(
                            owner,
                            [],
                            cancellationToken
                        );
                    }

                    generated = Generate(protector, generation, plan.Now);
                }

                await addSecretAsync(generated, cancellationToken);
                generatedSecrets.Add(generated);
                secrets[generated.SecretId] = generated;
                var auditEvent = CreateAuditEvent(
                    tenantId,
                    resourceServerId,
                    generated,
                    TenantKeyChanges.Generated,
                    generation.Reason,
                    plan.Now
                );
                auditEvents.Add(auditEvent);
            }
        }
        catch
        {
            // A remote key exists in its key management service once its generation returns, and when its store add, or
            // a later generation of the same plan, throws, no caller holds a result that names it, so it is destroyed
            // here before the failure propagates (ADR-1471, ADR-1556): the plan's keys are the caller's only once the
            // rollover returns them.
            if (generatedRemoteSecrets.Count > 0)
                await RemoteSecretDestroyer.DestroyAsync(generatedRemoteSecrets);

            throw;
        }

        return new TenantKeyRolloverResult
        {
            Secrets = [.. secrets.Values],
            AuditEvents = auditEvents,
            RemovedSecrets = removedSecrets,
            GeneratedSecrets = generatedSecrets,
        };
    }

    // The key is created in the provider's key management service; the secret stores only its public half and a
    // reference to it, so no master key is involved.
    private async ValueTask<PersistedSecret> GenerateRemoteAsync(
        string tenantId,
        string provider,
        TenantKeyGeneration generation,
        DateTimeOffset now,
        CancellationToken cancellationToken
    )
    {
        var specification = generation.Specification;
        var request = new GenerateRemoteSecretRequest
        {
            SecretId = CryptoService.GenerateResourceId(),
            Owner = SecretOwner.ForTenant(tenantId),
            Provider = provider,
            SecretType = specification.SecretType,
            KeySizeBits = specification.KeySizeBits,
            Curve = specification.Curve,
            Algorithm = specification.Algorithm,
            CreatedWhen = now,
            ActivatesWhen = generation.ActivatesWhen,
            RetiresWhen = generation.RetiresWhen,
            ExpiresWhen = generation.ExpiresWhen,
            ManagedBy = generation.ManagedBy,
        };
        return await SecretGenerator.GenerateRemoteSecretAsync(request, cancellationToken);
    }

    private PersistedSecret Generate(
        ISecretProtector protector,
        TenantKeyGeneration generation,
        DateTimeOffset now
    )
    {
        var specification = generation.Specification;
        var request = new GenerateSecretRequest
        {
            SecretId = CryptoService.GenerateResourceId(),
            SecretType = specification.SecretType,
            GenerationParameters = new SecretKeyGenerationParameters
            {
                KeySizeBits = specification.KeySizeBits,
                Curve = specification.Curve,
            },
            Use = specification.Use,
            Algorithm = specification.Algorithm,
            CreatedWhen = now,
            ActivatesWhen = generation.ActivatesWhen,
            RetiresWhen = generation.RetiresWhen,
            ExpiresWhen = generation.ExpiresWhen,
            ManagedBy = generation.ManagedBy,
        };
        using var generated = SecretGenerator.GenerateSecret(protector, request);
        return generated.Secret;
    }

    // Only the instants of the lifecycle change; the key's material and identity stay what they are, and the instants
    // stay in order, as every path that writes a secret guarantees, or the plan is refused as a whole.
    private static PersistedSecret WithLifecycle(
        PersistedSecret secret,
        DateTimeOffset activatesWhen,
        DateTimeOffset retiresWhen,
        DateTimeOffset expiresWhen
    )
    {
        var changed = secret with
        {
            ActivatesWhen = activatesWhen,
            RetiresWhen = retiresWhen,
            ExpiresWhen = expiresWhen,
        };

        if (!SecretLifecycle.TryValidate(changed, out var error))
        {
            throw new InvalidOperationException(
                $"The rollover plan leaves the key '{secret.SecretId}' with its lifecycle out of order: {error}"
            );
        }

        return changed;
    }

    private static TenantKeyAuditEvent CreateAuditEvent(
        string tenantId,
        string? resourceServerId,
        PersistedSecret secret,
        string change,
        string reason,
        DateTimeOffset now
    ) =>
        new()
        {
            EventId = Guid.CreateVersion7(now),
            EventTime = now,
            EventSource = AuditEventSources.OpenId,
            TenantId = tenantId,
            ResourceServerId = resourceServerId,
            Actor = AuditActor.System,
            Outcome = AuditOutcome.Success,
            Change = change,
            Reason = reason,
            SecretId = secret.SecretId,
            KeyId = secret.KeyId ?? secret.SecretId,
            SecretType = secret.SecretType,
            Algorithm = secret.Algorithm,
            Use = secret.Use,
            RemoteKeyProvider = GetRemoteKeyProvider(secret),
            ActivatesWhen = secret.ActivatesWhen,
            RetiresWhen = secret.RetiresWhen,
            ExpiresWhen = secret.ExpiresWhen,
        };

    // The provider is named by the secret's reference; a local key, and a reference that does not parse, name none.
    private static string? GetRemoteKeyProvider(PersistedSecret secret) =>
        SecretEncodings.IsRemote(secret.SecretEncoding)
        && RemoteKeyReference.TryParse(secret.EncodedValue, out var reference)
            ? reference.Provider
            : null;
}
