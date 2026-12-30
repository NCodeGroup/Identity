// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NCode.Buffers;
using NCode.Identity.Dispatch;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Ciba;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Grants;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Messages;
using NCode.Identity.OpenId.Authentication.Logging;
using NCode.Identity.OpenId.Authentication.OutboundHttp;
using NCode.Identity.OpenId.Authentication.Persistence;
using NCode.Identity.OpenId.Authentication.Tokens.Models;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Persistence.Tenants;
using NCode.Identity.Persistence;

namespace NCode.Identity.OpenId.Authentication.Endpoints.BackchannelAuthentication.Delivery;

/// <summary>
/// Executes a <see cref="CibaDeliveryJob"/> by <c>POST</c>ing the CIBA client notification (the completion ping, the
/// tokens, or the error payload of a denied push request per CIBA Core §12) to the client's
/// <c>client_notification_endpoint</c>, authenticated with the client notification token. A push delivery issues its
/// tokens when it runs, in the tenant of the request and for a request that is approved, also after the request's
/// lifetime has passed, so a token exists only for an approval that committed and an approval is never lost to a late
/// job. Issuing the tokens redeems the approval once before the tokens are minted, so tokens are issued at most once
/// per approval: a duplicate run of the job finds the request redeemed and issues nothing. A failure to mint the
/// tokens, also by cancellation, returns the approval to its approved state before the failure reaches the dispatcher,
/// so the retry issues them, and a return that itself fails is logged and leaves the failure of the mint as the one the
/// dispatcher sees; a <c>POST</c> that fails after the tokens were issued does not mint another set, so such a push
/// client recovers by starting a new request. A delivery that is skipped logs its reason. A delivery failure throws so
/// the <see cref="IJobDispatcher"/> retries the job (up to its attempt limit), giving CIBA ping and error delivery
/// at-least-once semantics. The response body is never read: the delivery waits for the status line and headers only,
/// so a hostile endpoint cannot make the server buffer a body. A failed delivery logs its cause before it throws.
/// </summary>
internal sealed class CibaDeliveryJobHandler(
    IHttpClientFactory httpClientFactory,
    IServiceScopeFactory serviceScopeFactory,
    IAmbientTenantAccessor ambientTenantAccessor,
    IOpenIdContextFactory openIdContextFactory,
    IPersistedGrantService persistedGrantService,
    IOpenIdClientResolver clientResolver,
    ICibaTokenResponseService tokenResponseService,
    TimeProvider timeProvider,
    ILogger<CibaDeliveryJobHandler> logger
) : IDispatchJobHandler<CibaDeliveryJob>
{
    private IServiceScopeFactory ServiceScopeFactory { get; } = serviceScopeFactory;
    private IAmbientTenantAccessor AmbientTenantAccessor { get; } = ambientTenantAccessor;
    private IOpenIdContextFactory OpenIdContextFactory { get; } = openIdContextFactory;
    private IPersistedGrantService PersistedGrantService { get; } = persistedGrantService;
    private IOpenIdClientResolver ClientResolver { get; } = clientResolver;
    private ICibaTokenResponseService TokenResponseService { get; } = tokenResponseService;
    private IHttpClientFactory HttpClientFactory { get; } = httpClientFactory;
    private TimeProvider TimeProvider { get; } = timeProvider;
    private ILogger Logger { get; } = logger;

    /// <inheritdoc />
    public async ValueTask HandleAsync(
        CibaDeliveryJob job,
        DispatchContext context,
        CancellationToken cancellationToken
    )
    {
        var body = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [OpenIdProtocol.Parameters.AuthReqId] = job.AuthReqId,
        };

        if (!string.IsNullOrEmpty(job.Error))
            body[OpenIdProtocol.Parameters.ErrorCode] = job.Error;

        if (
            string.IsNullOrEmpty(job.Error)
            && string.Equals(
                job.DeliveryMode,
                OpenIdProtocol.BackchannelTokenDeliveryModes.Push,
                StringComparison.Ordinal
            )
        )
        {
            if (!await TryAddTokensAsync(job, body, cancellationToken))
                return;
        }

        var json = JsonSerializer.Serialize(body);
        using var content = new StringContent(json, SecureEncoding.UTF8, "application/json");

        using var requestMessage = new HttpRequestMessage(HttpMethod.Post, job.EndpointUrl)
        {
            Content = content,
        };

        if (!string.IsNullOrEmpty(job.ClientNotificationToken))
        {
            requestMessage.Headers.Authorization = new AuthenticationHeaderValue(
                "Bearer",
                job.ClientNotificationToken
            );
        }

        using var httpClient = HttpClientFactory.CreateClient(GuardedHttpClient.Name);

        try
        {
            using var response = await httpClient.SendAsync(
                requestMessage,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken
            );

            // A non-success status throws, signaling the dispatcher to retry with back-off.
            response.EnsureSuccessStatusCode();
        }
        catch (Exception exception)
            when (OutboundFetchFailureReasons.IsFetchFailure(exception, cancellationToken))
        {
            OutboundDeliveryFailureLog.Report(
                job.EndpointUrl,
                exception,
                (uriForLog, reason) =>
                    Logger.CibaDeliveryFailed(job.ClientId, uriForLog, reason, exception)
            );

            throw;
        }
    }

    /// <summary>
    /// Issues the tokens of a push delivery and adds them to the notification body. The approval is redeemed once,
    /// before the tokens are minted, and also after the request's lifetime has passed. A failure to mint returns it to
    /// the approved state and is rethrown. No token is issued for a request that is revoked, missing, not approved,
    /// already redeemed or whose client no longer resolves, and such a delivery logs why it has nothing to send.
    /// </summary>
    /// <param name="job">The <see cref="CibaDeliveryJob"/> being delivered.</param>
    /// <param name="body">The notification body.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns><see langword="true"/> when the tokens were added to the body.</returns>
    private async ValueTask<bool> TryAddTokensAsync(
        CibaDeliveryJob job,
        Dictionary<string, object?> body,
        CancellationToken cancellationToken
    )
    {
        await using var scope = ServiceScopeFactory.CreateAsyncScope();
        using var tenantScope = AmbientTenantAccessor.BeginScope(job.TenantId);

        await using var openIdContext = await OpenIdContextFactory.CreateForBackgroundAsync(
            scope.ServiceProvider,
            job.TenantId,
            cancellationToken
        );

        var grantId = PersistedGrantService.CreateGrantId(
            job.TenantId,
            OpenIdConstants.PersistedGrantTypes.Ciba,
            job.AuthReqId
        );

        var persistedGrantOrNull = await PersistedGrantService.GetOrDefaultAsync<CibaGrant>(
            openIdContext,
            grantId,
            cancellationToken
        );

        if (persistedGrantOrNull is not { } persistedGrant)
            return SkipDelivery(job, "grant_unavailable");

        if (persistedGrant.Status is PersistedGrantStatus.Revoked)
            return SkipDelivery(job, "grant_revoked");

        if (persistedGrant.Payload.Status != DeviceAuthorizationStatus.Approved)
        {
            return SkipDelivery(
                job,
                persistedGrant.Payload.Status == DeviceAuthorizationStatus.Redeemed
                    ? "already_redeemed"
                    : "not_approved"
            );
        }

        var openIdClient = await ClientResolver.ResolveClientOrDefaultAsync(
            openIdContext,
            job.ClientId,
            cancellationToken
        );
        if (openIdClient is null)
            return SkipDelivery(job, "client_unavailable");

        // Redeeming the approval before minting makes the tokens exist at most once per approval: a duplicate run finds
        // the request redeemed. The redemption is a status of the payload, not the grant's consumption that a poll
        // spends, so a failed mint can return it to Approved, and it also applies after the request's lifetime.
        var redeemed = await PersistedGrantService.UpdatePayloadIncludingExpiredAsync<CibaGrant>(
            openIdContext,
            grantId,
            stored =>
                stored.Payload.Status == DeviceAuthorizationStatus.Approved
                    ? new PersistedGrantUpdate<CibaGrant>
                    {
                        Payload = stored.Payload with
                        {
                            Status = DeviceAuthorizationStatus.Redeemed,
                        },
                    }
                    : null,
            cancellationToken
        );
        if (!redeemed)
            return SkipDelivery(job, "already_redeemed");

        ITokenResponse tokenResponse;
        try
        {
            // Push delivery has no token-endpoint request, so there is no proof of possession to bind; the tokens are
            // plain bearer. A push-mode client never polls the token endpoint (CIBA Core §10.3).
            tokenResponse = await TokenResponseService.CreateTokenResponseAsync(
                openIdContext,
                openIdClient,
                persistedGrant.Payload,
                ProofOfPossessionBinding.Unbound,
                cancellationToken
            );
        }
        catch
        {
            // A restore that fails is logged and must not replace the mint's exception, which the dispatcher records.
            try
            {
                await PostCommitWork.RunAsync(
                    TimeProvider,
                    RestoreApprovalAsync,
                    (openIdContext, grantId)
                );
            }
            catch (Exception restoreException)
            {
                Logger.CibaPushApprovalRestoreFailed(job.ClientId, job.AuthReqId, restoreException);
            }

            throw;
        }

        body[OpenIdProtocol.Parameters.AccessToken] = tokenResponse.AccessToken;
        body[OpenIdProtocol.Parameters.TokenType] = tokenResponse.TokenType;

        if (tokenResponse.ExpiresIn is { } expiresIn)
            body[OpenIdProtocol.Parameters.ExpiresIn] = (long)expiresIn.TotalSeconds;

        if (!string.IsNullOrEmpty(tokenResponse.RefreshToken))
            body[OpenIdProtocol.Parameters.RefreshToken] = tokenResponse.RefreshToken;

        if (tokenResponse.RefreshTokenExpiresIn is { } refreshExpiresIn)
        {
            body[OpenIdProtocol.Parameters.RefreshTokenExpiresIn] = (long)
                refreshExpiresIn.TotalSeconds;
        }

        if (!string.IsNullOrEmpty(tokenResponse.IdToken))
            body[OpenIdProtocol.Parameters.IdToken] = tokenResponse.IdToken;

        if (tokenResponse.Scopes is { Count: > 0 } scopes)
            body[OpenIdProtocol.Parameters.Scope] = string.Join(' ', scopes);

        return true;
    }

    /// <summary>
    /// Returns a redeemed approval to its approved state after the tokens could not be minted, on its own bounded token
    /// so a cancelled delivery restores it too, and only while the request is still redeemed.
    /// </summary>
    /// <param name="state">The context and the identifiers of the grant.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>The <see cref="ValueTask"/> that represents the asynchronous operation.</returns>
    private async ValueTask RestoreApprovalAsync(
        (OpenIdContext OpenIdContext, PersistedGrantId GrantId) state,
        CancellationToken cancellationToken
    ) =>
        await PersistedGrantService.UpdatePayloadIncludingExpiredAsync<CibaGrant>(
            state.OpenIdContext,
            state.GrantId,
            stored =>
                stored.Payload.Status == DeviceAuthorizationStatus.Redeemed
                    ? new PersistedGrantUpdate<CibaGrant>
                    {
                        Payload = stored.Payload with
                        {
                            Status = DeviceAuthorizationStatus.Approved,
                        },
                    }
                    : null,
            cancellationToken
        );

    /// <summary>
    /// Logs why a push delivery has nothing to send.
    /// </summary>
    /// <param name="job">The <see cref="CibaDeliveryJob"/> being delivered.</param>
    /// <param name="reason">The reason the delivery is skipped.</param>
    /// <returns>Always <see langword="false"/>, so the caller returns it as its result.</returns>
    private bool SkipDelivery(CibaDeliveryJob job, string reason)
    {
        Logger.CibaPushDeliverySkipped(job.ClientId, reason);
        return false;
    }
}
