// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NCode.Coordination;
using NCode.Identity.Coordination;
using NCode.Identity.Dispatch;
using NCode.Identity.OpenId.Logging;
using NCode.Identity.OpenId.Persistence.Tenants;
using NCode.Identity.OpenId.Platform;
using NCode.Identity.Secrets.Persistence.Options;
using NCode.Secrets.RemoteKeys;

namespace NCode.Identity.OpenId.SecretProtection;

/// <summary>
/// Schedules the sweep of the remote keys that no stored secret names, once the replica's platform is materialized and
/// then every <see cref="RemoteKeyOptions.SweepInterval"/>: it dispatches one <see cref="RemoteKeySweepJob"/> for each
/// described remote key provider that creates keys. One replica runs each interval's pass, the one that claims the
/// interval's window through <see cref="PeriodicPassClaims"/>, and the dispatcher gives each provider's job its own
/// retries. A provider whose dispatch fails is logged and the others are dispatched.
/// </summary>
/// <remarks>
/// The service does nothing when <see cref="RemoteKeyOptions.SweepEnabled"/> is <c>false</c> or when no described
/// provider creates keys.
/// </remarks>
// See ADR-1478.
internal sealed class RemoteKeySweepService(
    IMaterializedPlatformAccessor materializedPlatformAccessor,
    IRemoteKeyDescriptorCatalog remoteKeyDescriptorCatalog,
    IJobDispatcher jobDispatcher,
    IAmbientTenantAccessor ambientTenantAccessor,
    IClaimService claimService,
    IOptions<CoordinationHostOptions> hostOptions,
    IOptions<SecretProtectionOptions> options,
    TimeProvider timeProvider,
    ILogger<RemoteKeySweepService> logger
) : BackgroundService
{
    /// <summary>
    /// The name of the pass, which names the claim of each interval's window.
    /// </summary>
    internal const string PassName = "remote-key-sweep";

    private IMaterializedPlatformAccessor MaterializedPlatformAccessor { get; } =
        materializedPlatformAccessor;
    private IRemoteKeyDescriptorCatalog RemoteKeyDescriptorCatalog { get; } =
        remoteKeyDescriptorCatalog;
    private IJobDispatcher JobDispatcher { get; } = jobDispatcher;
    private IAmbientTenantAccessor AmbientTenantAccessor { get; } = ambientTenantAccessor;
    private IClaimService ClaimService { get; } = claimService;
    private IOptions<CoordinationHostOptions> HostOptions { get; } = hostOptions;
    private IOptions<SecretProtectionOptions> Options { get; } = options;
    private TimeProvider TimeProvider { get; } = timeProvider;
    private ILogger<RemoteKeySweepService> Logger { get; } = logger;

    // Read on use, never in the constructor, so the options are not built while the container composes this service.
    private RemoteKeyOptions RemoteKeys => Options.Value.RemoteKeys;

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!RemoteKeys.SweepEnabled || !RemoteKeyDescriptorCatalog.ProvidersThatCreateKeys.Any())
            return;

        try
        {
            // The pass reads the shared state and dispatches through the platform, so it waits for the replica to
            // materialize its platform, as every hosted service that reads the store does.
            await MaterializedPlatformAccessor.GetPlatformAsync(stoppingToken);
            await RunAsync(stoppingToken);

            using var timer = new PeriodicTimer(RemoteKeys.SweepInterval, TimeProvider);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await RunAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Expected on shutdown.
        }
    }

    /// <summary>
    /// Runs one pass, when this replica claims the interval's window. A pass that fails is logged and run again at the
    /// next interval.
    /// </summary>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    internal async ValueTask RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            await RunCoreAsync(cancellationToken);
        }
        // A timeout throws OperationCanceledException with the token untouched; only a cancelled token is shutdown.
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            Logger.RemoteKeySweepPassFailed(exception);
        }
    }

    private async ValueTask RunCoreAsync(CancellationToken cancellationToken)
    {
        var now = TimeProvider.GetUtcNow();
        var claimed = await PeriodicPassClaims.TryClaimAsync(
            ClaimService,
            HostOptions.Value,
            PassName,
            RemoteKeys.SweepInterval,
            now,
            cancellationToken
        );
        if (!claimed)
            return;

        // The dispatch is the platform's, not a tenant's.
        using var unscoped = AmbientTenantAccessor.BeginUnscoped("remote key sweep dispatch");

        foreach (
            var descriptor in RemoteKeyDescriptorCatalog.ProvidersThatCreateKeys.OrderBy(
                x => x.Name,
                StringComparer.Ordinal
            )
        )
        {
            // One provider whose dispatch fails must not stop the pass, as the master key maintenance handles each
            // owner.
            try
            {
                var sweepJob = new RemoteKeySweepJob { Provider = descriptor.Name };
                await JobDispatcher.DispatchAsync(sweepJob, cancellationToken: cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                Logger.RemoteKeySweepDispatchFailed(descriptor.Name, exception);
            }
        }
    }
}
