// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using NCode.Identity.Bff.Auditing;
using NCode.Identity.Bff.Client;
using NCode.Identity.Bff.Diagnostics;
using NCode.Identity.Bff.Frontends;
using NCode.Identity.Bff.Logging;
using NCode.Identity.Bff.Sessions;
using NCode.Identity.OpenId;
using NCode.Identity.OpenId.Client;
using NCode.Jose.Time;

namespace NCode.Identity.Bff.Tokens;

/// <summary>
/// The default <see cref="IBffUserTokenService"/>, which serves cached tokens and refreshes stale ones.
/// </summary>
internal class DefaultBffUserTokenService(
    IBffSessionManager sessionManager,
    BffRefreshLeases refreshLeases,
    ITokenClient tokenClient,
    BffRefreshLocks refreshLocks,
    BffMetrics metrics,
    IBffAuditRecorder auditRecorder,
    BffFrontendCatalog frontends,
    TimeProvider timeProvider,
    ILogger<DefaultBffUserTokenService> logger
) : IBffUserTokenService
{
    private IBffSessionManager SessionManager { get; } = sessionManager;
    private BffRefreshLeases RefreshLeases { get; } = refreshLeases;
    private ITokenClient TokenClient { get; } = tokenClient;
    private BffRefreshLocks RefreshLocks { get; } = refreshLocks;
    private BffMetrics Metrics { get; } = metrics;
    private IBffAuditRecorder AuditRecorder { get; } = auditRecorder;
    private BffFrontendCatalog Frontends { get; } = frontends;
    private TimeProvider TimeProvider { get; } = timeProvider;
    private ILogger<DefaultBffUserTokenService> Logger { get; } = logger;

    /// <inheritdoc />
    public async ValueTask<BffTokenResult> GetAccessTokenAsync(
        IBffSessionScope scope,
        BffTokenRequest request,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(request);

        var state = await scope.ResolveAsync(cancellationToken);
        if (state is null)
            return BffTokenResult.Failure(
                StatusCodes.Status401Unauthorized,
                BffTokenFailureReasons.SessionRequired
            );

        var now = TimeProvider.GetUtcNow();
        var refreshBeforeExpiry = Frontends.Current.Options.Tokens.RefreshBeforeExpiry;
        if (
            BffTokenCache.TryGetFresh(
                state.Payload,
                BffTokenRequirementNames.User,
                request.Resource,
                request.Scope,
                now,
                refreshBeforeExpiry,
                out var cached
            )
        )
        {
            var token = new BffAccessToken(cached.Value, cached.TokenType, cached.ExpiresAt)
            {
                DPoPJwkThumbprint = cached.DPoPJwkThumbprint,
            };
            return BffTokenResult.Success(token);
        }

        if (state.Payload.RefreshToken is null)
            return await EndRefreshFailedAsync(scope, state);

        return await RefreshAsync(scope, state, request, cancellationToken);
    }

    [SuppressMessage(
        "Design",
        "NCID0003",
        Justification = "The work must complete whatever the caller does, so it runs on its own token and takes none (ADR-1291)."
    )]
    private async ValueTask<BffTokenResult> EndRefreshFailedAsync(
        IBffSessionScope scope,
        BffSessionState state
    )
    {
        await SessionManager.EndAsync(
            scope.HttpContext,
            state.StoreKey,
            state.Metadata,
            BffSessionEndReasons.RefreshFailed,
            CancellationToken.None
        );
        scope.OnSessionEnded();
        return BffTokenResult.Failure(
            StatusCodes.Status401Unauthorized,
            BffTokenFailureReasons.RefreshFailed
        );
    }

    private async ValueTask<BffTokenResult> RefreshAsync(
        IBffSessionScope scope,
        BffSessionState state,
        BffTokenRequest request,
        CancellationToken cancellationToken
    )
    {
        using var activity = BffActivities.Source.StartActivity(BffActivities.TokenRefresh);
        var startTimestamp = Stopwatch.GetTimestamp();
        var attempt = new RefreshAttempt();
        try
        {
            var result = await RefreshGatedAsync(scope, state, request, attempt, cancellationToken);
            RefreshCompleted(activity, startTimestamp, attempt, result.Reason);
            return result;
        }
        catch (Exception exception)
        {
            var errorType = exception.GetType().FullName;
            RefreshCompleted(activity, startTimestamp, attempt, errorType);
            throw;
        }
    }

    // The refresh is measured as the request experienced it: refreshed when it presented the refresh token, joined when
    // another request or replica refreshed the session for it, failed otherwise. See ADR-1197.
    private void RefreshCompleted(
        Activity? activity,
        long startTimestamp,
        RefreshAttempt attempt,
        string? failure
    )
    {
        var result =
            failure is not null ? BffMetrics.FailedResult
            : attempt.Presented ? BffMetrics.RefreshedResult
            : BffMetrics.JoinedResult;
        Metrics.TokenRefreshCompleted(startTimestamp, result, failure);

        if (activity is null)
            return;

        activity.SetTag(BffMetrics.RefreshResultAttribute, result);
        if (failure is null)
            return;

        activity.SetStatus(ActivityStatusCode.Error);
        activity.SetTag(BffMetrics.ErrorTypeAttribute, failure);
    }

    private async ValueTask<BffTokenResult> RefreshGatedAsync(
        IBffSessionScope scope,
        BffSessionState state,
        BffTokenRequest request,
        RefreshAttempt attempt,
        CancellationToken cancellationToken
    )
    {
        var tokenOptions = Frontends.Current.Options.Tokens;

        // inside a replica, refreshes of one session wait on that session's own lock
        using var held = await RefreshLocks.TryEnterAsync(
            BffRefreshLocks.UserPurpose,
            state.StoreKey,
            tokenOptions.RefreshLeaseDuration,
            cancellationToken
        );
        if (held is null)
            return BffTokenResult.Failure(
                StatusCodes.Status503ServiceUnavailable,
                BffTokenFailureReasons.RefreshWaitTimeout
            );

        return await RefreshLockedAsync(scope, state, request, attempt, cancellationToken);
    }

    private async ValueTask<BffTokenResult> RefreshLockedAsync(
        IBffSessionScope scope,
        BffSessionState state,
        BffTokenRequest request,
        RefreshAttempt attempt,
        CancellationToken cancellationToken
    )
    {
        var current = await SessionManager.LoadAsync(state.Handle, cancellationToken);
        if (current is null)
            return BffTokenResult.Failure(
                StatusCodes.Status401Unauthorized,
                BffTokenFailureReasons.SessionRequired
            );

        var result = await AcquireAndRefreshAsync(
            scope,
            current,
            request,
            attempt,
            cancellationToken
        );
        if (result is not null)
            return result;

        return await WaitForRefreshAsync(scope, current, request, attempt, cancellationToken);
    }

    private BffTokenResult? TryGetFresh(
        BffSessionPayload payload,
        BffTokenRequest request,
        DateTimeOffset now
    )
    {
        if (
            !BffTokenCache.TryGetFresh(
                payload,
                BffTokenRequirementNames.User,
                request.Resource,
                request.Scope,
                now,
                Frontends.Current.Options.Tokens.RefreshBeforeExpiry,
                out var cached
            )
        )
            return null;

        var token = new BffAccessToken(cached.Value, cached.TokenType, cached.ExpiresAt)
        {
            DPoPJwkThumbprint = cached.DPoPJwkThumbprint,
        };
        return BffTokenResult.Success(token);
    }

    /// <summary>
    /// Serves a fresh cached token, or tries to win the lease, pass its fence and refresh; returns <c>null</c> when
    /// another replica holds the lease, the fence refuses this one or the session's refresh token changed meanwhile.
    /// </summary>
    private async ValueTask<BffTokenResult?> AcquireAndRefreshAsync(
        IBffSessionScope scope,
        BffSessionState current,
        BffTokenRequest request,
        RefreshAttempt attempt,
        CancellationToken cancellationToken
    )
    {
        var tokenOptions = Frontends.Current.Options.Tokens;

        var now = TimeProvider.GetUtcNowWithPrecisionInSeconds();
        var fresh = TryGetFresh(current.Payload, request, now);
        if (fresh is not null)
            return fresh;

        var refreshToken = current.Payload.RefreshToken;
        if (refreshToken is null)
            return await EndRefreshFailedAsync(scope, current);

        var duration = tokenOptions.RefreshLeaseDuration;
        var hold = await RefreshLeases.TryAcquireAsync(
            current.StoreKey,
            refreshToken,
            duration,
            cancellationToken
        );
        if (hold is null)
            return null;

        try
        {
            // a holder whose grant passed to another, or that a newer holder fenced off, never presents
            if (!await RefreshLeases.TryAdmitAsync(hold, cancellationToken))
                return null;

            // a winner writes its tokens before it releases, so the session read before the lease may be stale
            var latest = await SessionManager.LoadAsync(current.Handle, cancellationToken);
            if (latest is null)
                return BffTokenResult.Failure(
                    StatusCodes.Status401Unauthorized,
                    BffTokenFailureReasons.SessionRequired
                );

            var fresher = TryGetFresh(latest.Payload, request, now);
            if (fresher is not null)
                return fresher;

            if (!string.Equals(latest.Payload.RefreshToken, refreshToken, StringComparison.Ordinal))
                return null;

            attempt.Presented = true;
            return await RequestAndStoreAsync(scope, latest, refreshToken, request, now);
        }
        finally
        {
            // releases only this hold: a lease another replica took after this one expired has another owner and stays
            await ReleaseLeaseAsync(hold);
        }
    }

    /// <summary>
    /// Releases the refresh lease that <paramref name="hold"/> holds, logging a provider that cannot be reached instead
    /// of failing. A lease that is not released expires on its own, so a store that cannot be reached never changes the
    /// refresh's result or hides its failure.
    /// </summary>
    /// <param name="hold">The refresh lease to release.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    // See ADR-1291.
    [SuppressMessage(
        "Design",
        "NCID0003",
        Justification = "The work must complete whatever the caller does, so it runs on its own token and takes none (ADR-1291)."
    )]
    private async ValueTask ReleaseLeaseAsync(BffRefreshHold hold)
    {
        try
        {
            await RefreshLeases.ReleaseAsync(hold, CancellationToken.None);
        }
        catch (BffStoreUnavailableException exception)
        {
            Logger.RefreshLeaseReleaseFailed(exception);
        }
    }

    private async ValueTask<BffTokenResult> WaitForRefreshAsync(
        IBffSessionScope scope,
        BffSessionState seen,
        BffTokenRequest request,
        RefreshAttempt attempt,
        CancellationToken cancellationToken
    )
    {
        // a refresh token is presented only under a lease this replica wins and the fence admits
        var deadline =
            TimeProvider.GetUtcNow() + Frontends.Current.Options.Tokens.RefreshLeaseDuration;
        var delay = TimeSpan.FromMilliseconds(50);
        var maxDelay = TimeSpan.FromMilliseconds(800);

        while (true)
        {
            await Task.Delay(delay, TimeProvider, cancellationToken);
            delay = delay * 2 < maxDelay ? delay * 2 : maxDelay;

            var loaded = await SessionManager.LoadAsync(seen.Handle, cancellationToken);
            if (loaded is null)
                return BffTokenResult.Failure(
                    StatusCodes.Status401Unauthorized,
                    BffTokenFailureReasons.SessionRequired
                );

            var now = TimeProvider.GetUtcNowWithPrecisionInSeconds();
            var fresh = TryGetFresh(loaded.Payload, request, now);
            if (fresh is not null)
                return fresh;

            var result = await AcquireAndRefreshAsync(
                scope,
                loaded,
                request,
                attempt,
                cancellationToken
            );
            if (result is not null)
                return result;

            if (TimeProvider.GetUtcNow() >= deadline)
                return BffTokenResult.Failure(
                    StatusCodes.Status503ServiceUnavailable,
                    BffTokenFailureReasons.RefreshWaitTimeout
                );
        }
    }

    [SuppressMessage(
        "Design",
        "NCID0003",
        Justification = "The work must complete whatever the caller does, so it runs on its own token and takes none (ADR-1291)."
    )]
    private async ValueTask<BffTokenResult> RequestAndStoreAsync(
        IBffSessionScope scope,
        BffSessionState current,
        string refreshToken,
        BffTokenRequest request,
        DateTimeOffset now
    )
    {
        var frontend = scope.RequireFrontend();
        var refreshRequest = new RefreshTokenRequest(refreshToken)
        {
            Resources = request.Resource is null ? [] : [request.Resource],
            Scope = request.Scope,
            DPoPJwkThumbprint = current.Payload.DPoPJwkThumbprint,
        };
        var subject = current.Metadata.Subject;

        TokenResult result;
        try
        {
            // The lease is won: a caller that aborts now must not lose the rotated refresh token, so nothing
            // but the client's request timeout ends the request or the write-back. See ADR-1291.
            result = await TokenClient.RequestTokenAsync(
                frontend.Registration,
                refreshRequest,
                CancellationToken.None
            );
        }
        catch (Exception exception)
            when (BffProviderFailures.IsUnavailable(exception, CancellationToken.None))
        {
            Logger.RefreshFailed(BffTokenFailureReasons.ProviderUnavailable, exception);
            await AuditRecorder.TokenRefreshFailedAsync(
                scope.HttpContext,
                subject,
                BffTokenFailureReasons.ProviderUnavailable,
                CancellationToken.None
            );
            return BffTokenResult.Failure(
                StatusCodes.Status503ServiceUnavailable,
                BffTokenFailureReasons.ProviderUnavailable
            );
        }

        if (!result.IsSuccess)
        {
            var error = result.Error.Error;
            Logger.RefreshFailed(error, null);
            await AuditRecorder.TokenRefreshFailedAsync(
                scope.HttpContext,
                subject,
                error,
                CancellationToken.None
            );

            if (
                !string.Equals(
                    error,
                    OpenIdProtocol.ErrorCodes.InvalidGrant,
                    StringComparison.Ordinal
                )
            )
                return BffTokenResult.Failure(
                    StatusCodes.Status502BadGateway,
                    BffTokenFailureReasons.ProviderError
                );

            await SessionManager.EndAsync(
                scope.HttpContext,
                current.StoreKey,
                current.Metadata,
                BffSessionEndReasons.RefreshFailed,
                CancellationToken.None
            );
            scope.OnSessionEnded();
            return BffTokenResult.Failure(
                StatusCodes.Status401Unauthorized,
                BffTokenFailureReasons.RefreshFailed
            );
        }

        var response = result.Response;
        var accessToken = response.AccessToken;
        if (string.IsNullOrEmpty(accessToken))
        {
            Logger.RefreshFailed(BffTokenFailureReasons.ProviderError, null);
            await AuditRecorder.TokenRefreshFailedAsync(
                scope.HttpContext,
                subject,
                BffTokenFailureReasons.ProviderError,
                CancellationToken.None
            );
            return BffTokenResult.Failure(
                StatusCodes.Status502BadGateway,
                BffTokenFailureReasons.ProviderError
            );
        }

        var expiresAt = response.ExpiresIn is { } expiresIn
            ? now + TimeSpan.FromSeconds(expiresIn)
            : now;
        var entry = new BffStoredAccessToken
        {
            Requirement = BffTokenRequirementNames.User,
            Resource = request.Resource,
            Scope = request.Scope,
            Value = accessToken,
            TokenType = string.IsNullOrEmpty(response.TokenType)
                ? OpenIdProtocol.TokenTypes.Bearer
                : response.TokenType,
            ExpiresAt = expiresAt,
            DPoPJwkThumbprint = result.DPoPJwkThumbprint,
        };

        DateTimeOffset? refreshExpiresAt = null;
        if (response.RefreshTokenExpiresIn is { } refreshSeconds)
        {
            refreshExpiresAt = now + TimeSpan.FromSeconds(refreshSeconds);
        }

        // a lost write is merged onto the newer version and never dropped
        var updated = await SessionManager.UpdateAsync(
            current,
            s => ApplyRefresh(s, entry, refreshToken, response.RefreshToken, refreshExpiresAt),
            CancellationToken.None
        );
        if (updated is null)
            return BffTokenResult.Failure(
                StatusCodes.Status401Unauthorized,
                BffTokenFailureReasons.SessionRequired
            );

        var token = new BffAccessToken(entry.Value, entry.TokenType, entry.ExpiresAt)
        {
            DPoPJwkThumbprint = entry.DPoPJwkThumbprint,
        };
        return BffTokenResult.Success(token);
    }

    private static BffSessionState ApplyRefresh(
        BffSessionState session,
        BffStoredAccessToken entry,
        string presentedRefreshToken,
        string? issuedRefreshToken,
        DateTimeOffset? refreshExpiresAt
    )
    {
        var payload = BffTokenCache.WithToken(session.Payload, entry);
        if (
            string.Equals(
                session.Payload.RefreshToken,
                presentedRefreshToken,
                StringComparison.Ordinal
            )
        )
        {
            payload = payload with { RefreshToken = issuedRefreshToken ?? presentedRefreshToken };
        }

        var metadata = session.Metadata;
        if (refreshExpiresAt is not { } cap || cap >= metadata.AbsoluteExpiresAt)
            return session with { Payload = payload };

        var idleExpiresAt = metadata.IdleExpiresAt < cap ? metadata.IdleExpiresAt : cap;
        var capped = new BffSessionMetadata
        {
            Frontend = metadata.Frontend,
            Authority = metadata.Authority,
            ClientId = metadata.ClientId,
            Issuer = metadata.Issuer,
            Subject = metadata.Subject,
            SessionId = metadata.SessionId,
            CreatedAt = metadata.CreatedAt,
            LastAccessedAt = metadata.LastAccessedAt,
            AbsoluteExpiresAt = cap,
            IdleExpiresAt = idleExpiresAt,
            ExtensionData = metadata.ExtensionData,
        };
        return session with { Metadata = capped, Payload = payload };
    }

    // Whether this request presented the refresh token, so a refresh it got without presenting it counts as joined.
    private sealed class RefreshAttempt
    {
        public bool Presented { get; set; }
    }
}
