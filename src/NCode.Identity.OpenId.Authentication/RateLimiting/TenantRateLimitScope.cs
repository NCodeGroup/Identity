// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.Extensions.Logging;
using NCode.Coordination;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Coordination;
using NCode.Identity.OpenId.Authentication.Logging;
using NCode.Identity.OpenId.Authentication.Metrics;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.RateLimiting;
using NCode.Identity.Settings;

namespace NCode.Identity.OpenId.Authentication.RateLimiting;

/// <summary>
/// The <see cref="RateLimitScope"/> of one request to a tenant: its counters lie in the tenant's keyspace, a limit is
/// read from the setting its <see cref="TenantRateLimit"/> names, in the client's effective settings when the stage
/// names a client and in the tenant's otherwise, and an unset limit is unlimited. Each judged limit is counted in
/// <c>ncode.identity.rate_limiting.requests</c> with the tenant's environment type, a refusal is logged with the
/// tenant's identifier, and the usage meters of a stage that admits the request are added to its rate-limit state.
/// </summary>
/// <param name="openIdContext">The <see cref="OpenIdContext"/> of the request.</param>
/// <param name="client">The confidential client the stage authenticated, if any.</param>
/// <param name="catalog">The catalog of the registered tenant limits.</param>
/// <param name="keyspaces">The provider of each tenant's keyspace.</param>
/// <param name="metrics">The metrics the judgements are counted in.</param>
/// <param name="logger">The logger a refusal is logged with.</param>
// See ADR-1246, ADR-1198 and ADR-1199.
internal sealed class TenantRateLimitScope(
    OpenIdContext openIdContext,
    OpenIdClient? client,
    ITenantRateLimitCatalog catalog,
    TenantKeyspaces keyspaces,
    AuthenticationMetrics metrics,
    ILogger logger
) : RateLimitScope
{
    private OpenIdContext OpenIdContext { get; } = openIdContext;

    // A client's effective settings merge its tenant's, so a scope that names a client reads them instead.
    private IReadOnlySettingCollection Settings { get; } =
        client?.Settings ?? openIdContext.Tenant.SettingsProvider.Collection;

    private ITenantRateLimitCatalog Catalog { get; } = catalog;

    private TenantKeyspaces Keyspaces { get; } = keyspaces;

    private AuthenticationMetrics Metrics { get; } = metrics;

    private ILogger Logger { get; } = logger;

    // The tenant's environment type tags each judgement's measurement; it is read once a limit applies to the request.
    private string? EnvironmentType { get; set; }

    /// <inheritdoc />
    public override Keyspace Keyspace => Keyspaces.ForTenant(OpenIdContext.Tenant.TenantId);

    /// <inheritdoc />
    public override RateLimitAllowance? GetAllowance(RateLimitDescriptor descriptor)
    {
        if (!Catalog.TryGet(descriptor.Name, out var tenantRateLimit))
            return descriptor.DefaultLimit is { } defaultLimit
                ? new RateLimitAllowance(defaultLimit, 0)
                : null;

        if (!Settings.TryGetValue(tenantRateLimit.LimitKey, out var limit))
            return null;

        var overage =
            tenantRateLimit.OverageKey is { } overageKey
            && Settings.TryGetValue(overageKey, out var overageLimit)
                ? overageLimit
                : 0;

        EnvironmentType ??= Settings.GetValue(OpenIdSettingKeys.EnvironmentType);
        return new RateLimitAllowance(limit, overage);
    }

    /// <inheritdoc />
    public override void OnJudged(
        string stage,
        IReadOnlyList<RateLimitJudgement> judgements,
        RateLimitDecision decision
    )
    {
        RecordJudgements(judgements);

        var state = RateLimitRequestState.Get(OpenIdContext.Http);
        if (decision.IsRejected)
        {
            state.IsRefused = true;
            return;
        }

        // A descriptor whose limit is unset still adds its usage meter: the tenant's usage is metered without a quota.
        foreach (var judgement in judgements)
        {
            if (
                Catalog.TryGet(judgement.Descriptor.Name, out var tenantRateLimit)
                && tenantRateLimit.UsageMeter is { } usageMeter
            )
                AddUsageMeter(state, usageMeter);
        }

        foreach (var judgement in judgements)
        {
            if (
                judgement.Result == RateLimitResults.Overage
                && Catalog.TryGet(judgement.Descriptor.Name, out var tenantRateLimit)
                && tenantRateLimit.OverageUsageMeter is { } overageUsageMeter
            )
                AddUsageMeter(state, overageUsageMeter);
        }
    }

    /// <summary>
    /// Counts each judged limit in <c>ncode.identity.rate_limiting.requests</c> with the tenant's environment type, and
    /// logs each refusal with the tenant's identifier; a judgement without a result is neither counted nor logged.
    /// </summary>
    /// <param name="judgements">The judgements of the stage.</param>
    private void RecordJudgements(IReadOnlyList<RateLimitJudgement> judgements)
    {
        foreach (var judgement in judgements)
        {
            if (judgement.Result is not { } result)
                continue;

            var descriptor = judgement.Descriptor;
            var environmentType =
                EnvironmentType ?? Settings.GetValue(OpenIdSettingKeys.EnvironmentType);
            Metrics.RateLimitJudged(descriptor.Name, result, environmentType);

            if (result == RateLimitResults.Rejected && judgement.Allowance is { } allowance)
                Logger.RateLimitExceeded(
                    OpenIdContext.Tenant.TenantId,
                    descriptor.Name,
                    allowance.Limit,
                    descriptor.Window
                );
        }
    }

    /// <summary>
    /// Adds a usage meter to the request's rate-limit state unless the state holds it: two registered descriptors, or a
    /// stage judged twice, may name one meter, and a request is billed for a meter once.
    /// </summary>
    /// <param name="state">The <see cref="RateLimitRequestState"/> of the request.</param>
    /// <param name="usageMeter">The usage meter to add.</param>
    private static void AddUsageMeter(RateLimitRequestState state, string usageMeter)
    {
        if (!state.UsageMeters.Contains(usageMeter))
            state.UsageMeters.Add(usageMeter);
    }
}
