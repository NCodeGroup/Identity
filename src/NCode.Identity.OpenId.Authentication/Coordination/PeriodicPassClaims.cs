// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Coordination;

namespace NCode.Identity.OpenId.Authentication.Coordination;

/// <summary>
/// Claims the window of a periodic pass, so one node runs the pass in each interval. The claim's name is the host's
/// keyspace, which <see cref="CoordinationHostOptions"/> names, followed by <see cref="Purpose"/> and the pass's name;
/// its window is the interval, counted from the Unix epoch, that holds the current instant.
/// </summary>
// See ADR-1223 and ADR-1554.
// The assemblies that run periodic passes share no package that can hold this helper, so it is copied byte for byte,
// apart from its namespace, in src/NCode.Identity.OpenId.Core/Coordination/PeriodicPassClaims.cs and
// src/NCode.Identity.OpenId.GlobalDirectory/PeriodicPassClaims.cs. Change all three together: PeriodicPassClaimsTests
// pins each copy to the same name and window.
internal static class PeriodicPassClaims
{
    /// <summary>
    /// The segment that follows the host's keyspace in the name of every periodic pass's claim.
    /// </summary>
    public const string Purpose = "periodic-pass";

    /// <summary>
    /// Gets how long a claim outlasts its window, so a node whose clock runs behind still finds it taken.
    /// </summary>
    public static TimeSpan SkewAllowance { get; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Gets the name of a pass's claim.
    /// </summary>
    /// <param name="hostOptions">The options that name the host's keyspace.</param>
    /// <param name="pass">The name of the pass.</param>
    /// <returns>The name every node of the cluster claims the pass's windows under.</returns>
    public static CoordinationKey CreateName(CoordinationHostOptions hostOptions, string pass)
    {
        var keyspace = new Keyspace(hostOptions.Cluster, [.. hostOptions.KeyspaceSegments]);
        return keyspace.CreateKey(Purpose, pass);
    }

    /// <summary>
    /// Gets the window of an interval that holds an instant.
    /// </summary>
    /// <param name="now">The instant.</param>
    /// <param name="interval">The pass's interval, a valid timer period, which the window drops below a millisecond
    /// of.</param>
    /// <returns>The window that holds <paramref name="now"/>.</returns>
    public static TimeWindow GetWindow(DateTimeOffset now, TimeSpan interval)
    {
        // A window is a whole number of milliseconds, and a timer period is at least one.
        var ticks = interval.Ticks - (interval.Ticks % TimeSpan.TicksPerMillisecond);
        var length = TimeSpan.FromTicks(ticks);
        return TimeWindow.Containing(now, length);
    }

    /// <summary>
    /// Claims the window of the interval that holds an instant for a pass.
    /// </summary>
    /// <param name="claimService">The claim primitive the nodes share.</param>
    /// <param name="hostOptions">The options that name the host's keyspace.</param>
    /// <param name="pass">The name of the pass.</param>
    /// <param name="interval">The pass's interval.</param>
    /// <param name="now">The instant the pass runs at.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous operation.</param>
    /// <returns><see langword="true"/> when this node claimed the window and runs the pass; otherwise,
    /// <see langword="false"/>.</returns>
    public static async ValueTask<bool> TryClaimAsync(
        IClaimService claimService,
        CoordinationHostOptions hostOptions,
        string pass,
        TimeSpan interval,
        DateTimeOffset now,
        CancellationToken cancellationToken
    )
    {
        var name = CreateName(hostOptions, pass);
        var window = GetWindow(now, interval);
        if (!window.TryCreateTimeToLive(now, SkewAllowance, out var timeToLive))
            return false;

        var status = await claimService.TryClaimAsync(
            name,
            window,
            timeToLive,
            options: null,
            cancellationToken
        );
        return status == ClaimStatus.Claimed;
    }
}
