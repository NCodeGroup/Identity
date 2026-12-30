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
using NCode.Identity.OpenId.Authentication.Logging;
using NCode.Identity.OpenId.Authentication.OutboundHttp;
using NCode.Identity.OpenId.Authentication.Persistence;
using NCode.Identity.OpenId.Authentication.Tokens.Models;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Persistence.Tenants;

namespace NCode.Identity.OpenId.Authentication.Endpoints.BackchannelAuthentication.Delivery;

/// <summary>
/// Executes a <see cref="CibaDeliveryJob"/> by <c>POST</c>ing the CIBA client notification (the completion ping, the
/// tokens, or the error payload of a denied push request per CIBA Core §12) to the client's
/// <c>client_notification_endpoint</c>, authenticated with the client notification token. A push delivery issues its
/// tokens when it runs, in the tenant of the request and for a request that is still approved, so a token exists only
/// for an approval that committed; an attempt that fails leaves tokens that were never disclosed, which expire. A
/// delivery failure throws so the <see cref="IJobDispatcher"/> retries the job (up to its attempt limit), giving CIBA
/// push and ping delivery at-least-once semantics. The response body is never read: the delivery waits for the status
/// line and headers only, so a hostile endpoint cannot make the server buffer a body. A failed delivery logs its cause
/// before it throws.
/// </summary>
internal sealed class CibaDeliveryJobHandler(
    IHttpClientFactory httpClientFactory,
    IServiceScopeFactory serviceScopeFactory,
    IAmbientTenantAccessor ambientTenantAccessor,
    IOpenIdContextFactory openIdContextFactory,
    IPersistedGrantService persistedGrantService,
    IOpenIdClientResolver clientResolver,
    ICibaTokenResponseService tokenResponseService,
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
    /// Issues the tokens of a push delivery and adds them to the notification body. No token is issued for a request
    /// that is no longer approved or whose client no longer resolves, and such a delivery has nothing to send.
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

        if (
            persistedGrantOrNull
            is not {
                Status: PersistedGrantStatus.Active,
                Payload.Status: DeviceAuthorizationStatus.Approved
            } persistedGrant
        )
        {
            return false;
        }

        var openIdClient = await ClientResolver.ResolveClientOrDefaultAsync(
            openIdContext,
            job.ClientId,
            cancellationToken
        );
        if (openIdClient is null)
            return false;

        // Push delivery has no token-endpoint request, so there is no proof of possession to bind; the tokens are plain
        // bearer. A push-mode client never polls the token endpoint (CIBA Core §10.3).
        var tokenResponse = await TokenResponseService.CreateTokenResponseAsync(
            openIdContext,
            openIdClient,
            persistedGrant.Payload,
            ProofOfPossessionBinding.Unbound,
            cancellationToken
        );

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
}
