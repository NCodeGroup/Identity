// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NCode.Coordination;
using NCode.Identity.Coordination;
using NCode.Identity.Events;
using NCode.Identity.OpenId.Logging;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.OpenId.Persistence.Tenants;
using NCode.Identity.OpenId.Platform;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Persistence;
using NCode.Identity.Persistence.Stores;
using NCode.Identity.Secrets.Persistence;
using NCode.Identity.Settings;
using NCode.Mediator;

namespace NCode.Identity.OpenId.Tenants.Keys;

/// <summary>
/// Rolls the keys of every seeded tenant of every enabled team over in the background, once the replica's platform is
/// materialized and then every <see cref="OpenIdTenantKeyRolloverOptions.Interval"/>: it generates the successor of a
/// key that nears its retirement, activates a published key when no key signs, retires a key the tenant's settings do
/// not use, and removes an expired key it provisioned, all while key provisioning is enabled; a key that opted in to
/// roll over as itself, whether the tenant's or one of its resource servers', is rolled over and removed the same way
/// whether or not provisioning is enabled. One replica runs each interval's pass, the one that claims the interval's
/// window through <see cref="PeriodicPassClaims"/>, and each tenant is changed in its own unit of work under the
/// tenant's optimistic concurrency, so a pass that overlaps a seed or another pass loses the race for that tenant and
/// leaves it to the winner; the audit event of each change is published once the unit of work has committed, so a lost
/// race records nothing. The pass runs team by team under the one platform-wide claim: it judges a team's tenants
/// against that team's effective settings, skips a disabled team, and logs a team it cannot handle before it goes on to
/// the next. A tenant that holds no key is left to its first materialization, which seeds it in full. A cell never
/// changes the keys of a tenant whose key custody is fenced by a move to or from another cell, because removing one
/// destroys a remote key that cell uses. A tenant the pass changed is announced, so every replica evicts it and serves
/// its keys as they are. The publishing and the announcement follow a committed change, so each runs on its own bounded
/// token, never the host's stopping token, and the announcement follows whatever the publishing did.
/// </summary>
// See ADR-1351 (an effect that follows a committed change runs on its own bounded token), ADR-1404 and ADR-1412.
internal sealed class TenantKeyRolloverService(
    IMaterializedPlatformAccessor materializedPlatformAccessor,
    IOptions<OpenIdOptions> optionsAccessor,
    ITenantKeyPolicy tenantKeyPolicy,
    ITenantKeyRolloverPlanner planner,
    ITenantKeyRollover rollover,
    ITenantKeyCustodyGuard custodyGuard,
    IEffectiveSettingsResolver effectiveSettingsResolver,
    IStoreManagerFactory storeManagerFactory,
    IAmbientTenantAccessor ambientTenantAccessor,
    IClaimService claimService,
    IOptions<CoordinationHostOptions> hostOptions,
    IEventPublisher eventPublisher,
    IRemoteSecretDestroyer remoteSecretDestroyer,
    IServiceScopeFactory serviceScopeFactory,
    TimeProvider timeProvider,
    ILogger<TenantKeyRolloverService> logger
) : BackgroundService
{
    /// <summary>
    /// The name of the pass, which names the claim of each interval's window.
    /// </summary>
    internal const string PassName = "tenant-key-rollover";

    // The tenants are read in pages, so the pass never holds every tenant's settings at once.
    private const int TenantPageSize = 100;
    private const int TeamPageSize = 100;

    /// <summary>
    /// The number of resource servers read in one page.
    /// </summary>
    private const int ResourceServerPageSize = 100;

    private IMaterializedPlatformAccessor MaterializedPlatformAccessor { get; } =
        materializedPlatformAccessor;
    private IOptions<OpenIdOptions> OptionsAccessor { get; } = optionsAccessor;
    private ITenantKeyPolicy TenantKeyPolicy { get; } = tenantKeyPolicy;
    private ITenantKeyRolloverPlanner Planner { get; } = planner;
    private ITenantKeyRollover Rollover { get; } = rollover;
    private ITenantKeyCustodyGuard CustodyGuard { get; } = custodyGuard;
    private IEffectiveSettingsResolver EffectiveSettingsResolver { get; } =
        effectiveSettingsResolver;
    private IStoreManagerFactory StoreManagerFactory { get; } = storeManagerFactory;
    private IAmbientTenantAccessor AmbientTenantAccessor { get; } = ambientTenantAccessor;
    private IClaimService ClaimService { get; } = claimService;
    private IOptions<CoordinationHostOptions> HostOptions { get; } = hostOptions;
    private IEventPublisher EventPublisher { get; } = eventPublisher;
    private IRemoteSecretDestroyer RemoteSecretDestroyer { get; } = remoteSecretDestroyer;
    private IServiceScopeFactory ServiceScopeFactory { get; } = serviceScopeFactory;
    private TimeProvider TimeProvider { get; } = timeProvider;
    private ILogger<TenantKeyRolloverService> Logger { get; } = logger;

    // Read on use, never in the constructor, so the options are not built while the container composes this service.
    private OpenIdTenantOptions Options => OptionsAccessor.Value.Tenant;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // The pass reads the store, so it waits for the replica to materialize its platform, as every hosted
            // service that reads the store does; a replica that was down rolls its tenants over as soon as it is up.
            await MaterializedPlatformAccessor.GetPlatformAsync(stoppingToken);
            await RollOverAsync(stoppingToken);

            using var timer = new PeriodicTimer(Options.KeyRollover.Interval, TimeProvider);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await RollOverAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Expected on shutdown.
        }
    }

    /// <summary>
    /// Runs one pass over every seeded tenant, when this replica claims the interval's window. A pass that fails is
    /// logged and run again at the next interval; a tenant that cannot be handled is logged and skipped, and the pass
    /// continues.
    /// </summary>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    internal async ValueTask RollOverAsync(CancellationToken cancellationToken)
    {
        try
        {
            await RollOverCoreAsync(cancellationToken);
        }
        // A timeout throws OperationCanceledException with the token untouched; only a cancelled token is shutdown.
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            Logger.TenantKeyRolloverPassFailed(exception);
        }
    }

    private async ValueTask RollOverCoreAsync(CancellationToken cancellationToken)
    {
        var options = Options;

        // A tenant whose provisioning is disabled has no provisioned keys to keep, but the keys that opted in to roll
        // over as themselves still do.
        IReadOnlyList<TenantKeySpecification> specifications = [];
        if (options.KeyProvisioning.Enabled)
        {
            // The startup validator refuses options that cannot be honored, and the seed reports them.
            var resolution = TenantKeyPolicy.ResolveSpecifications(options.KeyProvisioning);
            if (resolution.Errors.Count > 0)
                return;

            specifications = resolution.Specifications;
        }

        // One replica walks the tenants in each interval's window; the others find the window claimed. The per-tenant
        // unit of work, not the claim, is what keeps two writers from both changing a tenant's keys.
        var now = TimeProvider.GetUtcNow();
        var claimed = await PeriodicPassClaims.TryClaimAsync(
            ClaimService,
            HostOptions.Value,
            PassName,
            options.KeyRollover.Interval,
            now,
            cancellationToken
        );
        if (!claimed)
            return;

        // The pass walks the tenants of every team, outside any request.
        using var unscoped = AmbientTenantAccessor.BeginUnscoped("tenant key rollover");

        // The mediator is scoped (its handlers' unit of work is), and the pass runs outside any request, so the
        // announcements run in their own scope.
        await using var scope = ServiceScopeFactory.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        // Each team's tenants are judged against that team's effective settings, and the tenants of a team that is
        // disabled, or beneath a disabled team, are left as they are, because such a tenant is not served. See
        // ADR-1412, ADR-1426.
        var teamPage = new PageRequest { Limit = TeamPageSize };
        do
        {
            var teams = await GetTeamPageAsync(teamPage, cancellationToken);

            // A page whose ancestors cannot be read ends the pass, as a page that cannot be read does, and
            // RollOverAsync logs it.
            var disabledAncestorTeamIds = await GetDisabledAncestorTeamIdsAsync(
                teams.Items,
                cancellationToken
            );
            foreach (var team in teams.Items)
            {
                if (team.IsDisabled || team.AncestorTeamIds.Any(disabledAncestorTeamIds.Contains))
                    continue;

                try
                {
                    await RollOverTeamAsync(
                        team.TeamId,
                        mediator,
                        specifications,
                        cancellationToken
                    );
                }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                {
                    // One team that cannot be handled, say one with a settings document the platform's settings reject,
                    // must not stop the pass: the other teams still need their tenants' keys rolled over.
                    Logger.TenantKeyRolloverTeamFailed(team.TeamId, exception);
                }
            }

            teamPage = teamPage with { Cursor = teams.NextCursor };
        } while (teamPage.Cursor is not null);
    }

    private async ValueTask<PagedResult<PersistedTeam>> GetTeamPageAsync(
        PageRequest page,
        CancellationToken cancellationToken
    )
    {
        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var teamStore = storeManager.GetStore<ITeamStore>();
        return await teamStore.GetPageAsync(page, cancellationToken);
    }

    // Reads the ancestors of a page's enabled teams in one read and returns the identifiers of the disabled ones.
    private async ValueTask<IReadOnlySet<string>> GetDisabledAncestorTeamIdsAsync(
        IReadOnlyCollection<PersistedTeam> teams,
        CancellationToken cancellationToken
    )
    {
        var ancestorTeamIds = teams
            .Where(team => !team.IsDisabled)
            .SelectMany(team => team.AncestorTeamIds)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (ancestorTeamIds.Count == 0)
            return FrozenSet<string>.Empty;

        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var teamStore = storeManager.GetStore<ITeamStore>();
        var ancestors = await teamStore.GetManyAsync(ancestorTeamIds, cancellationToken);
        return ancestors
            .Where(team => team.IsDisabled)
            .Select(team => team.TeamId)
            .ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

    private async ValueTask RollOverTeamAsync(
        string teamId,
        IMediator mediator,
        IReadOnlyList<TenantKeySpecification> specifications,
        CancellationToken cancellationToken
    )
    {
        var parentSettings = await EffectiveSettingsResolver.ResolveTeamAsync(
            teamId,
            cancellationToken
        );

        var page = new PageRequest { Limit = TenantPageSize };
        do
        {
            PagedResult<PersistedTenantSettings> result;
            await using (
                var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken)
            )
            {
                var tenantStore = storeManager.GetStore<ITenantStore>();
                result = await tenantStore.GetSettingsPageAsync(teamId, page, cancellationToken);
            }

            foreach (var tenantSettings in result.Items)
            {
                try
                {
                    var committed = await RollOverTenantAsync(
                        tenantSettings,
                        parentSettings,
                        specifications,
                        cancellationToken
                    );
                    if (committed is not null)
                    {
                        await RunAfterCommitAsync(mediator, tenantSettings.TenantId, committed);
                    }
                }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                {
                    // One tenant that cannot be handled, say one with a settings document the settings of its parents
                    // reject, must not stop the pass: the others still need their keys rolled over.
                    Logger.TenantKeyRolloverFailed(tenantSettings.TenantId, exception);
                }

                try
                {
                    await RollOverResourceServersAsync(
                        tenantSettings,
                        parentSettings,
                        cancellationToken
                    );
                }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                {
                    // The tenant's own keys are done whatever became of its resource servers, and the next tenant still
                    // needs its keys rolled over.
                    Logger.ResourceServerListingFailed(tenantSettings.TenantId, exception);
                }
            }

            page = page with { Cursor = result.NextCursor };
        } while (page.Cursor is not null);
    }

    /// <summary>
    /// Rolls over the keys that opted in to roll over as themselves in each of the tenant's resource servers, under the
    /// tenant's effective settings, each resource server in its own unit of work, and asks the custody fence only for a
    /// resource server whose plan changes keys.
    /// </summary>
    /// <param name="tenantSettings">The settings of the tenant whose resource servers are rolled over.</param>
    /// <param name="parentSettings">The effective settings of the tenant's team.</param>
    /// <param name="cancellationToken">The token that stops the pass.</param>
    /// <returns>A task that completes once every resource server of the tenant has been handled.</returns>
    private async ValueTask RollOverResourceServersAsync(
        PersistedTenantSettings tenantSettings,
        IReadOnlySettingCollection parentSettings,
        CancellationToken cancellationToken
    )
    {
        var tenantId = tenantSettings.TenantId;
        var settings = EffectiveSettingsResolver.Resolve(
            parentSettings,
            OpenIdSettingScopes.Tenant,
            tenantSettings.Value
        );

        // The persistence layer scopes a resource server read to the ambient tenant.
        using var tenantScope = AmbientTenantAccessor.BeginScope(tenantId);

        // Per tenant the pass reads one page of the identifiers of the resource servers that hold an opted-in key, and
        // asks the custody fence only for a resource server whose plan changes keys.
        var page = new PageRequest { Limit = ResourceServerPageSize };
        do
        {
            PagedResult<string> result;
            await using (
                var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken)
            )
            {
                var resourceServerStore = storeManager.GetStore<IResourceServerStore>();
                result = await resourceServerStore.GetIdPageByManagedSecretAsync(
                    SecretManagers.KeyRollover,
                    page,
                    cancellationToken
                );
            }

            foreach (var resourceServerId in result.Items)
            {
                try
                {
                    var committed = await RollOverResourceServerAsync(
                        tenantId,
                        resourceServerId,
                        settings,
                        cancellationToken
                    );
                    if (committed is not null)
                    {
                        await RunAfterResourceServerCommitAsync(tenantId, committed);
                    }
                }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                {
                    // One resource server that cannot be handled must not stop the pass: the tenant's other resource
                    // servers still need their keys rolled over.
                    Logger.ResourceServerKeyRolloverFailed(tenantId, resourceServerId, exception);
                }
            }

            page = page with { Cursor = result.NextCursor };
        } while (page.Cursor is not null);
    }

    /// <summary>
    /// Changes one resource server's keys in its own unit of work, unless it is a system resource server or the
    /// tenant's key custody is fenced.
    /// </summary>
    /// <param name="tenantId">The identifier of the tenant that owns the resource server.</param>
    /// <param name="resourceServerId">The identifier of the resource server.</param>
    /// <param name="settings">The tenant's effective settings.</param>
    /// <param name="cancellationToken">The token that stops the pass.</param>
    /// <returns>The committed result, or <see langword="null"/> when nothing was committed.</returns>
    private async ValueTask<TenantKeyRolloverResult?> RollOverResourceServerAsync(
        string tenantId,
        string resourceServerId,
        IReadOnlySettingCollection settings,
        CancellationToken cancellationToken
    )
    {
        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var resourceServerStore = storeManager.GetStore<IResourceServerStore>();

        // Read again in this unit of work, so the plan is made from the keys the save is checked against.
        var resourceServer = await resourceServerStore.GetOrDefaultAsync(
            resourceServerId,
            cancellationToken
        );
        if (resourceServer is null)
            return null;

        // The platform owns a system resource server's keys.
        if (resourceServer.IsSystem)
            return null;

        var secrets = resourceServer.Secrets.Value;
        var now = TimeProvider.GetUtcNow();
        var plan = Planner.Plan([], secrets, settings, now);
        if (plan.IsEmpty)
            return null;

        // A cell never changes the keys of a tenant whose custody is fenced by a move, because removing one destroys a
        // remote key that cell uses (ADR-1514).
        var mayChangeKeys = await CustodyGuard.MayChangeKeysAsync(tenantId, cancellationToken);
        if (!mayChangeKeys)
            return null;

        var result = await Rollover.ApplyToResourceServerAsync(
            resourceServerStore,
            tenantId,
            resourceServerId,
            secrets,
            plan,
            cancellationToken
        );

        try
        {
            await storeManager.SaveChangesAsync(cancellationToken);
        }
        catch (StoreConcurrencyException)
        {
            // A management change or another pass changed the resource server first, and the store reports the conflict
            // before anything commits (ADR-1012), so no secret names a key the plan generated and it is destroyed here
            // (ADR-1471); the next pass plans again from what the winner wrote. Any other save failure, a cancellation
            // included, may follow a commit that took effect, so it propagates and the sweep destroys each key that no
            // stored secret names (ADR-1478).
            if (result.GeneratedSecrets.Count > 0)
                await RemoteSecretDestroyer.DestroyAsync(result.GeneratedSecrets);

            Logger.ResourceServerKeyRolloverLostRace(tenantId, resourceServerId);
            return null;
        }

        return result;
    }

    /// <summary>
    /// Publishes the audit events of a committed resource server change and destroys the keys it removed.
    /// </summary>
    /// <param name="tenantId">The identifier of the tenant that owns the resource server.</param>
    /// <param name="committed">The committed result whose audit events are published and whose removed secrets are
    /// destroyed.</param>
    /// <returns>A task that completes once the audit events are published and the removed keys are destroyed.</returns>
    // The change is committed, so its audit events are published on their own bounded token, and a key the pass removed
    // is destroyed in its key management service last, in a finally of its own. A change to a resource server's key
    // announces nothing, as a management change to one announces nothing. See ADR-1351 and ADR-1471.
    [SuppressMessage(
        "Design",
        "NCID0003",
        Justification = "The work follows a committed change and runs on its own bounded token, so no caller can pass a token that drops it (ADR-1351, ADR-1471)."
    )]
    private async ValueTask RunAfterResourceServerCommitAsync(
        string tenantId,
        TenantKeyRolloverResult committed
    )
    {
        try
        {
            await PostCommitWork.RunAsync(
                TimeProvider,
                PublishAuditEventsAsync,
                (tenantId, committed.AuditEvents)
            );
        }
        finally
        {
            await RemoteSecretDestroyer.DestroyAsync(committed.RemovedSecrets);
        }
    }

    // The change is committed, so its audit events are published and the tenant is announced on their own bounded
    // tokens: the host's stopping token reaches neither, so a host that stops between the commit and the publish cannot
    // leave a committed change unrecorded, and the announcement follows whatever the publishing did, because every
    // replica must still evict the tenant and serve its keys as they are. A key the pass removed is destroyed in its
    // key management service last, in a finally of its own, so a failed publish or announcement still destroys it; the
    // destroyer runs through PostCommitWork and never throws. See ADR-1351 and ADR-1471.
    [SuppressMessage(
        "Design",
        "NCID0003",
        Justification = "The work follows a committed change and runs on its own bounded token, so no caller can pass a token that drops it (ADR-1351, ADR-1471)."
    )]
    private async ValueTask RunAfterCommitAsync(
        IMediator mediator,
        string tenantId,
        TenantKeyRolloverResult committed
    )
    {
        try
        {
            try
            {
                await PostCommitWork.RunAsync(
                    TimeProvider,
                    PublishAuditEventsAsync,
                    (tenantId, committed.AuditEvents)
                );
            }
            finally
            {
                // The settings did not change, so nothing seeds the tenant again in the announcement.
                await PostCommitWork.RunAsync(
                    TimeProvider,
                    static (state, token) =>
                    {
                        var command = new TenantChangedCommand(
                            state.TenantId,
                            SettingsChanged: false
                        );
                        return state.Mediator.SendAsync(command, token);
                    },
                    (Mediator: mediator, TenantId: tenantId)
                );
            }
        }
        finally
        {
            await RemoteSecretDestroyer.DestroyAsync(committed.RemovedSecrets);
        }
    }

    // A change is audited once it is committed; a change a lost race discarded never is. No caller token reaches the
    // publishing, so every failure, its timeout included, is logged: the change stands, and the audit trail is the one
    // record that lacks it.
    private async ValueTask PublishAuditEventsAsync(
        (string TenantId, IReadOnlyList<TenantKeyAuditEvent> AuditEvents) state,
        CancellationToken cancellationToken
    )
    {
        try
        {
            foreach (var auditEvent in state.AuditEvents)
            {
                await EventPublisher.PublishAsync(auditEvent, cancellationToken);
            }
        }
        catch (Exception exception)
        {
            Logger.TenantKeyAuditPublishFailed(state.TenantId, exception);
        }
    }

    // Changes one tenant's keys in its own unit of work and returns the committed result, or null when nothing was
    // committed.
    private async ValueTask<TenantKeyRolloverResult?> RollOverTenantAsync(
        PersistedTenantSettings tenantSettings,
        IReadOnlySettingCollection parentSettings,
        IReadOnlyList<TenantKeySpecification> specifications,
        CancellationToken cancellationToken
    )
    {
        var tenantId = tenantSettings.TenantId;

        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var tenantStore = storeManager.GetStore<ITenantStore>();

        // A tenant that holds no key has never been seeded, or is being seeded right now by its first materialization,
        // which gives it every key it uses; the pass only rolls over the keys of a seeded tenant.
        var secrets = await tenantStore.GetSecretsOrDefaultAsync(tenantId, cancellationToken);
        if (secrets is null || secrets.Value.Count == 0)
            return null;

        var settings = EffectiveSettingsResolver.Resolve(
            parentSettings,
            OpenIdSettingScopes.Tenant,
            tenantSettings.Value
        );

        var now = TimeProvider.GetUtcNow();
        var plan = Planner.Plan(specifications, secrets.Value, settings, now);
        if (plan.IsEmpty)
            return null;

        // A cell never changes the keys of a tenant whose custody is fenced by a move, because removing one destroys a
        // remote key that cell uses (ADR-1514).
        var mayChangeKeys = await CustodyGuard.MayChangeKeysAsync(tenantId, cancellationToken);
        if (!mayChangeKeys)
            return null;

        var result = await Rollover.ApplyAsync(
            tenantStore,
            tenantId,
            secrets.Value,
            plan,
            cancellationToken
        );

        try
        {
            await storeManager.SaveChangesAsync(cancellationToken);
        }
        catch (StoreConcurrencyException)
        {
            // A seed or another pass changed the tenant's keys first, from the same facts, and the store reports the
            // conflict before anything commits (ADR-1012), so no secret names a key the plan generated and it is
            // destroyed here (ADR-1471); the winner's change stands, and the next pass plans again from what it wrote.
            // Any other save failure, a cancellation included, may follow a commit that took effect, so it propagates
            // and the sweep destroys each key that no stored secret names (ADR-1478).
            if (result.GeneratedSecrets.Count > 0)
                await RemoteSecretDestroyer.DestroyAsync(result.GeneratedSecrets);

            Logger.TenantKeyRolloverLostRace(tenantId);
            return null;
        }

        return result;
    }
}
