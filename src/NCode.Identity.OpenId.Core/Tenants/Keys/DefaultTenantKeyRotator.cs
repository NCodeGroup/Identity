// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Options;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Secrets.Persistence;
using NCode.Identity.Secrets.Persistence.DataContracts;

namespace NCode.Identity.OpenId.Tenants.Keys;

/// <summary>
/// Provides the default implementation of <see cref="ITenantKeyRotator"/>. In one unit of work it plans the rotation
/// through the rollover planner, applies it through the rollover, so the successor is generated as the rollover
/// generates keys, local or remote, and saves. It publishes no audit event and announces nothing: the caller records
/// the operator's change and announces the tenant.
/// </summary>
// See ADR-1556.
internal sealed class DefaultTenantKeyRotator(
    IOptions<OpenIdOptions> optionsAccessor,
    ITenantKeyPolicy tenantKeyPolicy,
    ITenantKeyRolloverPlanner planner,
    ITenantKeyRollover rollover,
    IEffectiveSettingsResolver effectiveSettingsResolver,
    IStoreManagerFactory storeManagerFactory,
    TimeProvider timeProvider
) : ITenantKeyRotator
{
    private const string NotRotatableProblem =
        "Only an asymmetric key the server generated, bound to an algorithm, rotates; replace an imported or bound key by importing or binding its successor.";

    private const string RetiredProblem =
        "The key no longer signs or encrypts, so it has nothing to hand over.";

    private IOptions<OpenIdOptions> OptionsAccessor { get; } = optionsAccessor;
    private ITenantKeyPolicy TenantKeyPolicy { get; } = tenantKeyPolicy;
    private ITenantKeyRolloverPlanner Planner { get; } = planner;
    private ITenantKeyRollover Rollover { get; } = rollover;
    private IEffectiveSettingsResolver EffectiveSettingsResolver { get; } =
        effectiveSettingsResolver;
    private IStoreManagerFactory StoreManagerFactory { get; } = storeManagerFactory;
    private TimeProvider TimeProvider { get; } = timeProvider;

    private static TenantKeyRotationResult Fail(
        TenantKeyRotationStatus status,
        string? problem = null
    ) => new() { Status = status, Problem = problem };

    private static string? GetSuccessorManager(PersistedSecret secret, bool? automaticRollover) =>
        automaticRollover switch
        {
            null => secret.ManagedBy,
            true => SecretManagers.KeyRollover,
            false => null,
        };

    /// <inheritdoc />
    public async ValueTask<TenantKeyRotationResult> RotateAsync(
        TenantKeyRotationRequest request,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(request);

        var tenantId = request.TenantId;
        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var tenantStore = storeManager.GetStore<ITenantStore>();
        var tenant = await tenantStore.GetOrDefaultAsync(tenantId, cancellationToken);
        if (tenant is null)
            return Fail(TenantKeyRotationStatus.NotFound);

        var held = tenant.Secrets.Value;
        var secret = held.FirstOrDefault(candidate =>
            string.Equals(candidate.SecretId, request.SecretId, StringComparison.Ordinal)
        );
        if (secret is null)
            return Fail(TenantKeyRotationStatus.NotFound);

        if (
            request.ConcurrencyToken is not null
            && !string.Equals(
                request.ConcurrencyToken,
                secret.ConcurrencyToken,
                StringComparison.Ordinal
            )
        )
        {
            return Fail(TenantKeyRotationStatus.Conflict);
        }

        if (!TenantKeyCustody.IsHeld(tenant.KeyCustody))
            return Fail(TenantKeyRotationStatus.Fenced);

        var now = TimeProvider.GetUtcNow();
        var specification = TenantKeyPolicy.Describe(secret);
        if (specification is null)
            return Fail(TenantKeyRotationStatus.NotRotatable, NotRotatableProblem);

        if (secret.RetiresWhen <= now || secret.IsExpired(now))
            return Fail(TenantKeyRotationStatus.NotRotatable, RetiredProblem);

        var lifetimes = await ReadLifetimesAsync(tenant, cancellationToken);
        var activatesWhen = request.ActivatesWhen ?? now + lifetimes.ActivationDelay;
        var retiresWhen = request.RetiresWhen ?? activatesWhen + lifetimes.Lifetime;
        if (activatesWhen < now)
        {
            return Fail(TenantKeyRotationStatus.InvalidInstants, "activatesWhen is in the past.");
        }

        if (retiresWhen <= activatesWhen)
        {
            return Fail(
                TenantKeyRotationStatus.InvalidInstants,
                "retiresWhen must be after activatesWhen."
            );
        }

        var rotation = new TenantKeyRotation
        {
            Secret = secret,
            Specification = specification.Value,
            ActivatesWhen = activatesWhen,
            RetiresWhen = retiresWhen,
            RetirementGrace = lifetimes.RetirementGrace,
            ManagedBy = GetSuccessorManager(secret, request.AutomaticRollover),
        };
        var plan = Planner.PlanRotation(rotation, held, now);
        var result = await Rollover.ApplyAsync(
            tenantStore,
            tenantId,
            held,
            plan,
            cancellationToken
        );

        try
        {
            await storeManager.SaveChangesAsync(cancellationToken);
        }
        catch (StoreConcurrencyException)
        {
            return Fail(TenantKeyRotationStatus.Conflict);
        }

        var heldIds = held.Select(candidate => candidate.SecretId)
            .ToHashSet(StringComparer.Ordinal);
        var successor = result.Secrets.FirstOrDefault(candidate =>
            !heldIds.Contains(candidate.SecretId)
        );
        var rotated =
            result.Secrets.FirstOrDefault(candidate =>
                string.Equals(candidate.SecretId, secret.SecretId, StringComparison.Ordinal)
            ) ?? secret;
        return new TenantKeyRotationResult
        {
            Status = TenantKeyRotationStatus.Rotated,
            Successor = successor,
            Rotated = rotated,
        };
    }

    private async ValueTask<TenantKeyLifetimes> ReadLifetimesAsync(
        PersistedTenant tenant,
        CancellationToken cancellationToken
    )
    {
        var teamSettings = await EffectiveSettingsResolver.ResolveTeamAsync(
            tenant.TeamId,
            cancellationToken
        );
        var settings = EffectiveSettingsResolver.Resolve(
            teamSettings,
            OpenIdSettingScopes.Tenant,
            tenant.Settings.Value
        );
        var tokenLifetimeSettings = OptionsAccessor.Value.Tenant.KeyRollover.TokenLifetimeSettings;
        return TenantKeyLifetimes.Read(settings, tokenLifetimeSettings);
    }
}
