// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Logging;
using NCode.Identity.OpenId.Authentication.Metrics;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Settings;

namespace NCode.Identity.OpenId.Authentication.ClaimShaping;

/// <summary>
/// Runs the registered claim shapers of one stage in the order the catalog gives, each with a bound on its time.
/// </summary>
// See ADR-1570.
internal sealed class ClaimShapingRunner(
    IClaimShaperCatalog catalog,
    TimeProvider timeProvider,
    AuthenticationMetrics metrics,
    ILogger<ClaimShapingRunner> logger
)
{
    /// <summary>
    /// Gets the time a shaper has to finish before its run is cancelled and fails.
    /// </summary>
    internal static TimeSpan ShaperTimeout { get; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Gets the catalog that orders the registered shapers and selects those that apply.
    /// </summary>
    private IClaimShaperCatalog Catalog { get; } = catalog;

    /// <summary>
    /// Gets the clock that times each shaper and bounds its run.
    /// </summary>
    private TimeProvider TimeProvider { get; } = timeProvider;

    /// <summary>
    /// Gets the metrics that record each shaper's run.
    /// </summary>
    private AuthenticationMetrics Metrics { get; } = metrics;

    /// <summary>
    /// Gets the logger that records a failed shaper.
    /// </summary>
    private ILogger<ClaimShapingRunner> Logger { get; } = logger;

    /// <summary>
    /// Gets the shapers that apply to a stage for a client, in run order, by the client's <c>claim_shapers</c>
    /// selection.
    /// </summary>
    /// <param name="stage">The stage, from <see cref="ClaimShapingStages"/>.</param>
    /// <param name="openIdClient">The client the token or response is for.</param>
    /// <returns>The shapers to run, which is empty when none applies.</returns>
    public IReadOnlyList<ClaimShaperRegistration> GetApplying(
        string stage,
        OpenIdClient openIdClient
    )
    {
        openIdClient.Settings.TryGetValue(OpenIdSettingKeys.ClaimShapers, out var selection);
        return Catalog.GetApplying(stage, selection);
    }

    /// <summary>
    /// Runs each shaper registered for a stage over the claims of one token or response.
    /// </summary>
    /// <param name="stage">The stage, from <see cref="ClaimShapingStages"/>.</param>
    /// <param name="applying">The shapers to run, from <see cref="GetApplying"/>.</param>
    /// <param name="openIdContext">The context of the current request, whose services supply the shapers.</param>
    /// <param name="event">The event that describes the token or response.</param>
    /// <param name="api">The API the shapers read and change the claims through.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <exception cref="ClaimShapingException">A shaper threw or ran past its bound.</exception>
    public async ValueTask RunAsync(
        string stage,
        IReadOnlyList<ClaimShaperRegistration> applying,
        OpenIdContext openIdContext,
        ClaimShapingEvent @event,
        IClaimShapingApi api,
        CancellationToken cancellationToken
    )
    {
        var context = new ClaimShapingContext(@event, api);

        foreach (var registration in applying)
        {
            var shaper = (IClaimShaper)
                openIdContext.Http.RequestServices.GetRequiredService(registration.ShaperType);

            using var timeoutSource = new CancellationTokenSource(ShaperTimeout, TimeProvider);
            using var linkedSource = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                timeoutSource.Token
            );

            var startTimestamp = TimeProvider.GetTimestamp();
            try
            {
                var shaping = shaper.ShapeAsync(context, linkedSource.Token);
                if (!shaping.IsCompletedSuccessfully)
                {
                    // The runner stops waiting at the bound even for a shaper that ignores its token.
                    await shaping
                        .AsTask()
                        .WaitAsync(ShaperTimeout, TimeProvider, cancellationToken);
                }

                var elapsed = TimeProvider.GetElapsedTime(startTimestamp);
                Metrics.RecordClaimShaping(registration.Name, stage, applied: true, elapsed);
            }
            catch (Exception exception)
                when (exception is not OperationCanceledException
                    || !cancellationToken.IsCancellationRequested
                )
            {
                var elapsed = TimeProvider.GetElapsedTime(startTimestamp);
                Metrics.RecordClaimShaping(registration.Name, stage, applied: false, elapsed);
                Logger.ClaimShaperFailed(exception, registration.Name, stage, @event.ClientId);
                throw new ClaimShapingException(registration.Name, stage, exception);
            }
        }
    }
}
