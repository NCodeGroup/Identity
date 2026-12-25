// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NCode.Coordination;
using NCode.Identity.OpenId.Authentication.Coordination;
using NCode.Identity.OpenId.Authentication.Logging;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Persistence.DataContracts;
using NCode.Identity.OpenId.Persistence.Stores;
using NCode.Identity.OpenId.Persistence.Tenants;
using NCode.Identity.OpenId.Platform;
using NCode.Identity.Persistence.Stores;

namespace NCode.Identity.OpenId.Authentication.Sessions;

/// <summary>
/// Terminates the sessions that ended while no request used them, every
/// <see cref="EndedSessionTerminationOptions.Interval"/>, once the replica has materialized its platform. One replica
/// runs each interval's pass, the one that claims the interval's window through <see cref="PeriodicPassClaims"/>: it
/// reads the sessions that are not revoked and have ended in pages of <see cref="PageSize"/> sessions, and terminates
/// each in the context of its tenant, which revokes the grants issued under it, notifies its relying parties, and
/// audits the termination. A session that cannot be terminated, such as a malformed one, is logged and skipped, so the
/// pass terminates the sessions after it. A pass that fails is logged and run again at the next interval.
/// </summary>
// See ADR-1223 and ADR-1395.
internal sealed class EndedSessionTerminationService(
    IMaterializedPlatformAccessor materializedPlatformAccessor,
    IServiceScopeFactory serviceScopeFactory,
    IStoreManagerFactory storeManagerFactory,
    IAmbientTenantAccessor ambientTenantAccessor,
    IOpenIdContextFactory openIdContextFactory,
    ISessionService sessionService,
    IClaimService claimService,
    IOptions<CoordinationHostOptions> hostOptions,
    IOptions<EndedSessionTerminationOptions> optionsAccessor,
    TimeProvider timeProvider,
    ILogger<EndedSessionTerminationService> logger
) : BackgroundService
{
    /// <summary>
    /// The name of the pass, which names the claim of each interval's window.
    /// </summary>
    internal const string PassName = "ended-session-termination";

    /// <summary>
    /// The number of sessions read in one page.
    /// </summary>
    internal const int PageSize = 100;

    private IMaterializedPlatformAccessor MaterializedPlatformAccessor { get; } =
        materializedPlatformAccessor;
    private IServiceScopeFactory ServiceScopeFactory { get; } = serviceScopeFactory;
    private IStoreManagerFactory StoreManagerFactory { get; } = storeManagerFactory;
    private IAmbientTenantAccessor AmbientTenantAccessor { get; } = ambientTenantAccessor;
    private IOpenIdContextFactory OpenIdContextFactory { get; } = openIdContextFactory;
    private ISessionService SessionService { get; } = sessionService;
    private IClaimService ClaimService { get; } = claimService;
    private IOptions<CoordinationHostOptions> HostOptions { get; } = hostOptions;
    private IOptions<EndedSessionTerminationOptions> OptionsAccessor { get; } = optionsAccessor;
    private TimeProvider TimeProvider { get; } = timeProvider;
    private ILogger<EndedSessionTerminationService> Logger { get; } = logger;

    // Read on use, never in the constructor, so the options are not built while the container composes this service.
    private EndedSessionTerminationOptions Options => OptionsAccessor.Value;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // The pass waits until the replica materializes its platform: when it starts, or, when the store cannot be
            // read then, at its first request.
            await MaterializedPlatformAccessor.GetPlatformAsync(stoppingToken);

            using var timer = new PeriodicTimer(Options.Interval, TimeProvider);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await TerminateEndedSessionsAsync(stoppingToken);
            }
        }
        catch (Exception) when (stoppingToken.IsCancellationRequested)
        {
            // Expected on shutdown; a hosted service never throws on stop.
        }
    }

    /// <summary>
    /// Terminates the sessions that ended while no request used them, unless another replica claimed the window of this
    /// interval. A pass that fails is logged and does not throw.
    /// </summary>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    internal async ValueTask TerminateEndedSessionsAsync(CancellationToken cancellationToken)
    {
        try
        {
            var now = TimeProvider.GetUtcNow();

            // Replicas that run in one interval claim the same window, so one of them runs the pass. A pass that two
            // replicas run anyway is harmless because each session is terminated once.
            var claimed = await PeriodicPassClaims.TryClaimAsync(
                ClaimService,
                HostOptions.Value,
                PassName,
                Options.Interval,
                now,
                cancellationToken
            );
            if (!claimed)
                return;

            var count = 0;
            string? cursor = null;
            do
            {
                var page = await GetPageAsync(now, cursor, cancellationToken);

                var sessionIdsByTenant = new Dictionary<string, List<string>>(
                    StringComparer.Ordinal
                );
                foreach (var grant in page.Items)
                {
                    if (grant.SessionId is not { Length: > 0 } sessionId)
                        continue;

                    if (!sessionIdsByTenant.TryGetValue(grant.TenantId, out var sessionIds))
                    {
                        sessionIds = [];
                        sessionIdsByTenant.Add(grant.TenantId, sessionIds);
                    }

                    sessionIds.Add(sessionId);
                }

                foreach (var (tenantId, sessionIds) in sessionIdsByTenant)
                {
                    count += await TerminateTenantSessionsAsync(
                        tenantId,
                        sessionIds,
                        cancellationToken
                    );
                }

                cursor = page.NextCursor;
            } while (cursor is not null);

            if (count > 0)
                Logger.EndedSessionsTerminated(count);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            Logger.EndedSessionTerminationFailed(exception);
        }
    }

    /// <summary>
    /// Reads one page of the sessions that are not revoked and have ended at <paramref name="now"/> in its own unit of
    /// work.
    /// </summary>
    /// <param name="now">The time at or before which the end of a session selects it.</param>
    /// <param name="cursor">The cursor of the page to read; <see langword="null"/> reads the first page.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the page of session grants.</returns>
    private async ValueTask<PagedResult<PersistedGrant>> GetPageAsync(
        DateTimeOffset now,
        string? cursor,
        CancellationToken cancellationToken
    )
    {
        // The page holds the ended sessions of every tenant.
        using var _ = AmbientTenantAccessor.BeginUnscoped("ended session termination");
        await using var storeManager = await StoreManagerFactory.CreateAsync(cancellationToken);
        var store = storeManager.GetStore<IGrantStore>();
        var pageRequest = new PageRequest { Cursor = cursor, Limit = PageSize };
        return await store.GetUnrevokedExpiredPageAsync(
            OpenIdConstants.PersistedGrantTypes.Session,
            now,
            pageRequest,
            cancellationToken
        );
    }

    /// <summary>
    /// Terminates the specified sessions of one tenant that have ended, in a scope and a context of their own. A tenant
    /// whose context cannot be created is logged and skipped, so the other tenants' sessions are terminated.
    /// </summary>
    /// <param name="tenantId">The identifier of the tenant of the sessions.</param>
    /// <param name="sessionIds">The opaque identifiers (<c>sid</c>) of the sessions.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing the count of
    /// sessions that this call terminated.</returns>
    private async ValueTask<int> TerminateTenantSessionsAsync(
        string tenantId,
        List<string> sessionIds,
        CancellationToken cancellationToken
    )
    {
        await using var scope = ServiceScopeFactory.CreateAsyncScope();

        // The sessions belong to this tenant, so reading and terminating them runs under its scope.
        using var tenantScope = AmbientTenantAccessor.BeginScope(tenantId);

        OpenIdContext openIdContext;
        try
        {
            openIdContext = await OpenIdContextFactory.CreateForBackgroundAsync(
                scope.ServiceProvider,
                tenantId,
                cancellationToken
            );
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            Logger.EndedSessionTerminationFailedForTenant(tenantId, exception);
            return 0;
        }

        await using (openIdContext)
        {
            var count = 0;
            foreach (var sessionId in sessionIds)
            {
                if (
                    await TryTerminateSessionAsync(
                        openIdContext,
                        tenantId,
                        sessionId,
                        cancellationToken
                    )
                )
                {
                    ++count;
                }
            }

            return count;
        }
    }

    /// <summary>
    /// Terminates the specified session if it has ended. A session that cannot be terminated, such as a malformed one
    /// that a request reading it would fail on, is logged and skipped, so one session does not stop the pass from
    /// terminating the sessions after it.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> of the session's tenant.</param>
    /// <param name="tenantId">The identifier of the tenant of the session.</param>
    /// <param name="sessionId">The opaque identifier (<c>sid</c>) of the session.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation, containing
    /// <see langword="true"/> when this call terminated the session.</returns>
    private async ValueTask<bool> TryTerminateSessionAsync(
        OpenIdContext openIdContext,
        string tenantId,
        string sessionId,
        CancellationToken cancellationToken
    )
    {
        try
        {
            return await SessionService.TerminateIfEndedAsync(
                openIdContext,
                sessionId,
                cancellationToken
            );
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            Logger.EndedSessionTerminationFailedForSession(tenantId, sessionId, exception);
            return false;
        }
    }
}
