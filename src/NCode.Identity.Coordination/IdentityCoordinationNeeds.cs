// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;
using NCode.Coordination;

namespace NCode.Identity.Coordination;

/// <summary>
/// The needs NCode.Identity meets through NCode.Coordination, each a <see cref="FeatureRequirement"/> that names the
/// primitive the need uses and the guarantees it relies on, so a host's start fails when the provider bound to that
/// primitive cannot keep them.
/// </summary>
[PublicAPI]
public static class IdentityCoordinationNeeds
{
    /// <summary>
    /// Creates a need that relies on a primitive that is linearizable until a failover, on the server's clock.
    /// </summary>
    /// <param name="feature">The name of the feature that has the need.</param>
    /// <param name="primitive">The primitive the need uses.</param>
    /// <returns>The requirement that names both guarantees.</returns>
    private static FeatureRequirement Linearizable(string feature, Primitive primitive) =>
        new(feature, primitive, Guarantees.LinearizableUntilFailover, Guarantees.ServerClock);

    /// <summary>
    /// Gets the need that a DPoP proof's <c>jti</c> is accepted once across every node (RFC 9449).
    /// </summary>
    public static FeatureRequirement DPoPProofReplay { get; } =
        Linearizable("identity.dpop-proof-replay", Primitives.Occurrence);

    /// <summary>
    /// Gets the need that a client assertion's <c>jti</c> is accepted once across every node (RFC 7523).
    /// </summary>
    public static FeatureRequirement ClientAssertionReplay { get; } =
        Linearizable("identity.client-assertion-replay", Primitives.Occurrence);

    /// <summary>
    /// Gets the need that any node recognizes a DPoP nonce the server issued, which a record holds until it expires.
    /// </summary>
    public static FeatureRequirement DPoPNonce { get; } =
        Linearizable("identity.dpop-nonce", Primitives.Record);

    /// <summary>
    /// Gets the need that a login transaction is redeemed exactly once.
    /// </summary>
    public static FeatureRequirement LoginTransaction { get; } =
        Linearizable("identity.login-transaction", Primitives.Record);

    /// <summary>
    /// Gets the need that an email code's guesses are counted by compare-and-swap and the code is redeemed exactly
    /// once.
    /// </summary>
    public static FeatureRequirement EmailCode { get; } =
        Linearizable("identity.email-code", Primitives.Record);

    /// <summary>
    /// Gets the need that a pending second-factor enrollment counts its guesses by compare-and-swap and is confirmed
    /// exactly once.
    /// </summary>
    public static FeatureRequirement SecondFactorEnrollment { get; } =
        Linearizable("identity.second-factor-enrollment", Primitives.Record);

    /// <summary>
    /// Gets the need that any node reads the recent proof of an end user's session, which a record holds until it
    /// expires.
    /// </summary>
    public static FeatureRequirement SessionProof { get; } =
        Linearizable("identity.session-proof", Primitives.Record);

    /// <summary>
    /// Gets the need that a tenant transfer key is taken exactly once.
    /// </summary>
    public static FeatureRequirement TenantTransferKey { get; } =
        Linearizable("identity.tenant-transfer-key", Primitives.Record);

    /// <summary>
    /// Gets the need that a session is updated by compare-and-swap, with a sliding expiry.
    /// </summary>
    public static FeatureRequirement Session { get; } =
        Linearizable("identity.session", Primitives.Record);

    /// <summary>
    /// Gets the need that sessions are found by the provider's <c>sid</c> or <c>sub</c> for back-channel logout, and by
    /// their client for retirement, by listing the records of an index, which hold any number of entries.
    /// </summary>
    public static FeatureRequirement SessionIndex { get; } =
        Linearizable("identity.session-index", Primitives.Record);

    /// <summary>
    /// Gets the need that a session's record and its index entries are written together and removed together, or not at
    /// all, whichever partitions their keys belong to.
    /// </summary>
    public static FeatureRequirement SessionWrite { get; } =
        new(
            "identity.session-write",
            Primitives.Transaction,
            Guarantees.LinearizableUntilFailover,
            Guarantees.ServerClock,
            Guarantees.AtomicAcrossPartitions
        );

    /// <summary>
    /// Gets the need that a refresh token is presented at most once across nodes.
    /// </summary>
    public static FeatureRequirement RefreshTokenLease { get; } =
        Linearizable("identity.refresh-token-lease", Primitives.Lease);

    /// <summary>
    /// Gets the need that one node at a time retires the sessions of a removed frontend, under a lease that expires on
    /// its own and that only its holder releases.
    /// </summary>
    public static FeatureRequirement SessionRetirementLease { get; } =
        Linearizable("identity.session-retirement-lease", Primitives.Lease);

    /// <summary>
    /// Gets the need that rate limits, daily quotas, the email codes sent and failed password and client authentication
    /// attempts are counted across nodes.
    /// </summary>
    public static FeatureRequirement RateLimit { get; } =
        Linearizable("identity.rate-limit", Primitives.Counter);

    /// <summary>
    /// Gets the need that a periodic pass, such as grant pruning or key rollover, runs on one node per interval.
    /// </summary>
    public static FeatureRequirement PeriodicPass { get; } =
        Linearizable("identity.periodic-pass", Primitives.Claim);

    /// <summary>
    /// Gets the need that one node at a time creates a tenant's audit stream, behind a guard that is deleted only by
    /// its owner and expires on its own.
    /// </summary>
    public static FeatureRequirement AuditStreamCreateGuard { get; } =
        Linearizable("identity.audit-stream-create-guard", Primitives.Record);

    /// <summary>
    /// Gets the need that one node reconciles each change of a team's settings, behind a lease that expires on its own.
    /// </summary>
    public static FeatureRequirement TeamSettingsReconciliationLease { get; } =
        Linearizable("identity.team-settings-reconciliation-lease", Primitives.Record);

    /// <summary>
    /// Gets the need that a cell's client assertion at the directory is accepted once across every node.
    /// </summary>
    public static FeatureRequirement DirectoryAssertionReplay { get; } =
        Linearizable("identity.directory-assertion-replay", Primitives.Occurrence);

    /// <summary>
    /// Gets the need that the DPoP proof of a replicated management token is accepted once across every node.
    /// </summary>
    public static FeatureRequirement ManagementProofReplay { get; } =
        Linearizable("identity.management-proof-replay", Primitives.Occurrence);

    /// <summary>
    /// Gets the need that a logout token's <c>jti</c> is handled once across every node.
    /// </summary>
    public static FeatureRequirement LogoutTokenReplay { get; } =
        Linearizable("identity.logout-token-replay", Primitives.Record);

    /// <summary>
    /// Gets the need that a redirect sign-in's transaction is created only while absent and taken exactly once.
    /// </summary>
    public static FeatureRequirement RedirectSignIn { get; } =
        Linearizable("identity.redirect-sign-in", Primitives.Record);

    /// <summary>
    /// Gets the need that tenant, team, platform-settings and master-key changes reach every node, and that a node that
    /// may have missed one knows so and revalidates.
    /// </summary>
    public static FeatureRequirement ChangeNotification { get; } =
        new(
            "identity.change-notification",
            Primitives.Notification,
            Guarantees.AtMostOnceWithGapDetection
        );

    /// <summary>
    /// Gets the need that a commit of dispatch jobs wakes the drainers of every node, which otherwise poll.
    /// </summary>
    public static FeatureRequirement DispatchWake { get; } =
        new("identity.dispatch-wake", Primitives.Notification, Guarantees.AtMostOnce);

    /// <summary>
    /// Gets the need that the drainers learn when a node leaves, so they release the claims its session held at once.
    /// </summary>
    public static FeatureRequirement DispatchMembership { get; } =
        Linearizable("identity.dispatch-membership", Primitives.Membership);

    /// <summary>
    /// Gets the need that the concurrent deliveries of dispatch jobs that share a concurrency key, and of one tenant's
    /// jobs, are bounded across nodes by slots that end with their holder's session.
    /// </summary>
    public static FeatureRequirement DispatchConcurrency { get; } =
        Linearizable("identity.dispatch-concurrency", Primitives.Semaphore);

    /// <summary>
    /// Gets every need, in the order this type declares them.
    /// </summary>
    public static IReadOnlyList<FeatureRequirement> All { get; } =
    [
        DPoPProofReplay,
        ClientAssertionReplay,
        DPoPNonce,
        LoginTransaction,
        EmailCode,
        SecondFactorEnrollment,
        SessionProof,
        TenantTransferKey,
        Session,
        SessionIndex,
        SessionWrite,
        RefreshTokenLease,
        SessionRetirementLease,
        RateLimit,
        PeriodicPass,
        AuditStreamCreateGuard,
        TeamSettingsReconciliationLease,
        DirectoryAssertionReplay,
        ManagementProofReplay,
        LogoutTokenReplay,
        RedirectSignIn,
        ChangeNotification,
        DispatchWake,
        DispatchMembership,
        DispatchConcurrency,
    ];
}
