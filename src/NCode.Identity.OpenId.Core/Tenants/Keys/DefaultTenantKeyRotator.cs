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
/// generates keys, local or remote, and saves. A save that loses to another change of the tenant's keys destroys the
/// successor's key in its key management service, and any other save failure leaves it to the sweep. It publishes no
/// audit event and announces nothing: the caller records the operator's change and announces the tenant.
/// </summary>
/// <param name="optionsAccessor">The accessor of the OpenID options, which hold the rollover's token lifetimes.</param>
/// <param name="tenantKeyPolicy">The policy that describes the specification a held key was generated as.</param>
/// <param name="planner">The planner that plans the rotation.</param>
/// <param name="rollover">The rollover that applies the plan and generates the successor.</param>
/// <param name="effectiveSettingsResolver">The resolver of the tenant's effective settings.</param>
/// <param name="storeManagerFactory">The factory of the unit of work the rotation runs in.</param>
/// <param name="remoteSecretDestroyer">The destroyer of the successor's key when the save loses its race.</param>
/// <param name="timeProvider">The provider of the current time.</param>
// See ADR-1556.
internal sealed class DefaultTenantKeyRotator(
    IOptions<OpenIdOptions> optionsAccessor,
    ITenantKeyPolicy tenantKeyPolicy,
    ITenantKeyRolloverPlanner planner,
    ITenantKeyRollover rollover,
    IEffectiveSettingsResolver effectiveSettingsResolver,
    IStoreManagerFactory storeManagerFactory,
    IRemoteSecretDestroyer remoteSecretDestroyer,
    TimeProvider timeProvider
) : ITenantKeyRotator
{
    /// <summary>
    /// The problem of a key the server cannot generate a successor for.
    /// </summary>
    private const string NotRotatableProblem =
        "Only an asymmetric key the server generated, bound to an algorithm and a use, rotates; replace an imported or bound key by importing or binding its successor.";

    /// <summary>
    /// The problem of a key that has retired or expired.
    /// </summary>
    private const string RetiredProblem =
        "The key no longer signs or encrypts, so it has nothing to hand over.";

    private IOptions<OpenIdOptions> OptionsAccessor { get; } = optionsAccessor;
    private ITenantKeyPolicy TenantKeyPolicy { get; } = tenantKeyPolicy;
    private ITenantKeyRolloverPlanner Planner { get; } = planner;
    private ITenantKeyRollover Rollover { get; } = rollover;
    private IEffectiveSettingsResolver EffectiveSettingsResolver { get; } =
        effectiveSettingsResolver;
    private IStoreManagerFactory StoreManagerFactory { get; } = storeManagerFactory;
    private IRemoteSecretDestroyer RemoteSecretDestroyer { get; } = remoteSecretDestroyer;
    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <summary>
    /// Creates the result of a rotation that did not rotate the key.
    /// </summary>
    /// <param name="status">The outcome of the rotation.</param>
    /// <param name="problem">The sentence that says why the key was not rotated, if any.</param>
    /// <returns>The result that carries <paramref name="status"/> and <paramref name="problem"/>.</returns>
    private static TenantKeyRotationResult Fail(string status, string? problem = null) =>
        new() { Status = status, Problem = problem };

    /// <summary>
    /// Gets the manager of the successor: omitted keeps the rotated key's manager, <see langword="true"/> gives
    /// <see cref="SecretManagers.KeyRollover"/> and <see langword="false"/> gives none.
    /// </summary>
    /// <param name="secret">The key being rotated.</param>
    /// <param name="automaticRollover">Whether the successor opts in to rollover, or <see langword="null"/>.</param>
    /// <returns>The manager of the successor, or <see langword="null"/> for none.</returns>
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
            return Fail(TenantKeyRotationStatuses.NotFound);

        var held = tenant.Secrets.Value;
        var secret = FindSecret(held, request.SecretId);
        if (secret is null)
            return Fail(TenantKeyRotationStatuses.NotFound);

        if (
            request.ConcurrencyToken is not null
            && !string.Equals(
                request.ConcurrencyToken,
                secret.ConcurrencyToken,
                StringComparison.Ordinal
            )
        )
        {
            return Fail(TenantKeyRotationStatuses.Conflict);
        }

        if (!TenantKeyCustody.IsHeld(tenant.KeyCustody))
            return Fail(TenantKeyRotationStatuses.Fenced);

        var now = TimeProvider.GetUtcNow();
        var specification = TenantKeyPolicy.Describe(secret);
        if (specification is null)
            return Fail(TenantKeyRotationStatuses.NotRotatable, NotRotatableProblem);

        if (secret.RetiresWhen <= now || secret.IsExpired(now))
            return Fail(TenantKeyRotationStatuses.NotRotatable, RetiredProblem);

        var lifetimes = await ReadLifetimesAsync(tenant, cancellationToken);
        if (request.HandOverNow && request.ActivatesWhen is not null)
        {
            return Fail(
                TenantKeyRotationStatuses.InvalidInstants,
                "Send activatesWhen or handOverNow, not both."
            );
        }

        // A caller's instant is always behind the server's by the request's latency, so an instant within the tenant's
        // clock skew before now is taken as now, and one earlier than that is refused (ADR-1556).
        var activatesWhen = now + lifetimes.ActivationDelay;
        if (request.HandOverNow)
        {
            activatesWhen = now;
        }
        else if (request.ActivatesWhen is { } requested)
        {
            if (requested < now - lifetimes.ClockSkew)
            {
                return Fail(
                    TenantKeyRotationStatuses.InvalidInstants,
                    "activatesWhen is in the past."
                );
            }

            activatesWhen = requested < now ? now : requested;
        }

        var retiresWhen = request.RetiresWhen ?? activatesWhen + lifetimes.Lifetime;

        if (retiresWhen <= activatesWhen)
        {
            return Fail(
                TenantKeyRotationStatuses.InvalidInstants,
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
            // The successor's key exists in its key management service before the save, and a save that loses to
            // another change of the tenant's keys fails before anything commits (ADR-1012), leaving no secret that
            // names it, so it is destroyed here (ADR-1471, ADR-1556). The lost race is rethrown, so the route group's
            // StoreConcurrencyEndpointFilter answers it with its 412. Any other save failure, a cancellation included,
            // may follow a commit that took effect, so it propagates and the sweep destroys the key if no stored secret
            // names it (ADR-1478).
            if (result.GeneratedSecrets.Count > 0)
                await RemoteSecretDestroyer.DestroyAsync(result.GeneratedSecrets);

            throw;
        }

        PersistedSecret? successor = null;
        PersistedSecret? rotated = null;
        var retired = new List<PersistedSecret>();
        var retiredIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var retirement in plan.Retirements)
        {
            retiredIds.Add(retirement.Secret.SecretId);
        }

        foreach (var candidate in result.Secrets)
        {
            if (string.Equals(candidate.SecretId, secret.SecretId, StringComparison.Ordinal))
            {
                if (retiredIds.Contains(candidate.SecretId))
                    rotated = candidate;
            }
            else if (FindSecret(held, candidate.SecretId) is null)
                successor ??= candidate;
            else if (retiredIds.Contains(candidate.SecretId))
                retired.Add(candidate);
        }

        return new TenantKeyRotationResult
        {
            Status = TenantKeyRotationStatuses.Rotated,
            Successor = successor,
            Rotated = rotated,
            Retired = [.. retired],
        };
    }

    /// <summary>
    /// Finds the secret with the given identifier among the held secrets.
    /// </summary>
    /// <param name="secrets">The secrets the tenant holds.</param>
    /// <param name="secretId">The identifier of the secret to find.</param>
    /// <returns>The matching secret, or <see langword="null"/> when none matches.</returns>
    private static PersistedSecret? FindSecret(
        IReadOnlyCollection<PersistedSecret> secrets,
        string secretId
    )
    {
        foreach (var candidate in secrets)
        {
            if (string.Equals(candidate.SecretId, secretId, StringComparison.Ordinal))
                return candidate;
        }

        return null;
    }

    /// <summary>
    /// Reads the activation delay, lifetime and retirement grace of the tenant's keys from its effective settings.
    /// </summary>
    /// <param name="tenant">The tenant that holds the key.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The lifetimes of the tenant's keys.</returns>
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
