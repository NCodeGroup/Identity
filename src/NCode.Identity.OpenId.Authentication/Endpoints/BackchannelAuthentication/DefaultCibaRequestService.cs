// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.Dispatch;
using NCode.Identity.OpenId.Authentication.Clients;
using NCode.Identity.OpenId.Authentication.Endpoints.BackchannelAuthentication.Delivery;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Ciba;
using NCode.Identity.OpenId.Authentication.Endpoints.Token.Grants;
using NCode.Identity.OpenId.Authentication.Persistence;
using NCode.Identity.OpenId.Authentication.Subject;
using NCode.Identity.OpenId.Authentication.Tokens.Models;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Messages;
using NCode.Identity.OpenId.Settings;
using NCode.Identity.Registration.AspNetCore;

namespace NCode.Identity.OpenId.Authentication.Endpoints.BackchannelAuthentication;

/// <summary>
/// Provides a default implementation of <see cref="ICibaRequestService"/> that records the out-of-band approve/deny
/// decision on the pending CIBA grant and, for ping or push delivery, creates a durable, retryable
/// <see cref="CibaDeliveryJob"/> that notifies the client (ping), delivers the issued tokens (push), or tells the
/// client its request was denied. The decision dispatches the job in its unit of work.
/// </summary>
internal sealed class DefaultCibaRequestService(
    IPersistedGrantService persistedGrantService,
    ICibaTokenResponseService tokenResponseService
) : ICibaRequestService
{
    private IPersistedGrantService PersistedGrantService { get; } = persistedGrantService;
    private ICibaTokenResponseService TokenResponseService { get; } = tokenResponseService;

    /// <inheritdoc />
    public async ValueTask<bool> ApproveAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        string authReqId,
        SubjectAuthentication subjectAuthentication,
        CancellationToken cancellationToken
    )
    {
        var pendingOrNull = await GetPendingAsync(openIdContext, authReqId, cancellationToken);
        if (!pendingOrNull.HasValue)
            return false;

        // The approving subject is validated before the approval is recorded: push delivery issues the tokens at
        // approval, and a refused approval denies the request. See ADR-1225.
        if (
            !await IsSubjectValidAsync(
                openIdContext,
                openIdClient,
                subjectAuthentication,
                cancellationToken
            )
        )
        {
            await DenyAsync(openIdContext, openIdClient, authReqId, cancellationToken);
            return false;
        }

        var grantId = PersistedGrantService.CreateGrantId(
            openIdContext.Tenant.TenantId,
            OpenIdConstants.PersistedGrantTypes.Ciba,
            authReqId
        );

        // Only the call that decides a pending request delivers, and the delivery commits with the decision. A lost
        // race runs the decision again, so the job, whose push tokens are issued once, is created on the first attempt
        // that finds the request pending and reused by the attempts that follow. See ADR-1222 and ADR-1558.
        CibaDeliveryJob? job = null;
        var isJobCreated = false;
        return await PersistedGrantService.UpdatePayloadAsync<CibaGrant>(
            openIdContext,
            grantId,
            async (stored, token) =>
            {
                if (stored.Payload.Status != DeviceAuthorizationStatus.Pending)
                    return null;

                var payload = stored.Payload with
                {
                    Status = DeviceAuthorizationStatus.Approved,
                    SubjectAuthentication = subjectAuthentication,
                };

                if (!isJobCreated)
                {
                    job = await CreateApprovalJobAsync(
                        openIdContext,
                        openIdClient,
                        authReqId,
                        payload,
                        token
                    );
                    isJobCreated = true;
                }

                return new PersistedGrantUpdate<CibaGrant>
                {
                    Payload = payload,
                    Jobs = job is null ? null : [job],
                };
            },
            cancellationToken
        );
    }

    /// <summary>
    /// Creates the durable, retryable job that delivers an approval to the client's notification endpoint, so a failed
    /// delivery is retried out of band: a ping for ping delivery and the issued tokens for push delivery. Poll delivery
    /// has no job.
    /// </summary>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> associated with the current request.</param>
    /// <param name="openIdClient">The client the request belongs to.</param>
    /// <param name="authReqId">The <c>auth_req_id</c> of the approved request.</param>
    /// <param name="payload">The approved request.</param>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> that may be used to cancel the asynchronous
    /// operation.</param>
    /// <returns>The job, or <c>null</c> when the client is notified by no job.</returns>
    private async ValueTask<CibaDeliveryJob?> CreateApprovalJobAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        string authReqId,
        CibaGrant payload,
        CancellationToken cancellationToken
    )
    {
        if (CreateDeliveryJob(openIdClient, authReqId, payload) is not { } job)
            return null;

        if (
            string.Equals(
                job.DeliveryMode,
                OpenIdProtocol.BackchannelTokenDeliveryModes.Push,
                StringComparison.Ordinal
            )
        )
        {
            // Issue the tokens now; a push-mode client never polls the token endpoint (CIBA §10.3). Push delivery has
            // no token-endpoint request, so there is no proof of possession to bind — the tokens are plain bearer.
            var tokenResponse = await TokenResponseService.CreateTokenResponseAsync(
                openIdContext,
                openIdClient,
                payload,
                ProofOfPossessionBinding.Unbound,
                cancellationToken
            );

            job = job with
            {
                AccessToken = tokenResponse.AccessToken,
                TokenType = tokenResponse.TokenType,
                ExpiresInSeconds = tokenResponse.ExpiresIn is { } expiresIn
                    ? (long)expiresIn.TotalSeconds
                    : null,
                RefreshToken = tokenResponse.RefreshToken,
                RefreshTokenExpiresInSeconds = tokenResponse.RefreshTokenExpiresIn
                    is { } refreshExpiresIn
                    ? (long)refreshExpiresIn.TotalSeconds
                    : null,
                IdToken = tokenResponse.IdToken,
                Scope = tokenResponse.Scopes is { Count: > 0 } scopes
                    ? string.Join(' ', scopes)
                    : null,
            };
        }

        return job;
    }

    /// <summary>
    /// Creates the jobs that tell a ping or push client its request was denied, so it does not wait for a request that
    /// can no longer be approved. A ping tells the client to poll, and the token endpoint answers <c>access_denied</c>;
    /// a push carries the error payload (CIBA Core §10.2, §12).
    /// </summary>
    /// <param name="openIdClient">The client the request belongs to.</param>
    /// <param name="authReqId">The <c>auth_req_id</c> of the denied request.</param>
    /// <param name="payload">The request as stored.</param>
    /// <returns>The jobs, or <c>null</c> when the client is notified by no job.</returns>
    // See ADR-1085.
    private static IReadOnlyList<IDispatchJob>? CreateDenialJobs(
        OpenIdClient openIdClient,
        string authReqId,
        CibaGrant payload
    )
    {
        if (CreateDeliveryJob(openIdClient, authReqId, payload) is not { } job)
            return null;

        if (
            string.Equals(
                job.DeliveryMode,
                OpenIdProtocol.BackchannelTokenDeliveryModes.Push,
                StringComparison.Ordinal
            )
        )
        {
            job = job with { Error = OpenIdProtocol.ErrorCodes.AccessDenied };
        }

        return [job];
    }

    private static CibaDeliveryJob? CreateDeliveryJob(
        OpenIdClient openIdClient,
        string authReqId,
        CibaGrant payload
    )
    {
        var isPing = string.Equals(
            payload.DeliveryMode,
            OpenIdProtocol.BackchannelTokenDeliveryModes.Ping,
            StringComparison.Ordinal
        );
        var isPush = string.Equals(
            payload.DeliveryMode,
            OpenIdProtocol.BackchannelTokenDeliveryModes.Push,
            StringComparison.Ordinal
        );
        if (!isPing && !isPush)
            return null;

        var endpoint = openIdClient.Settings.GetValue(OpenIdSettingKeys.ClientNotificationEndpoint);
        if (string.IsNullOrEmpty(endpoint))
            return null;

        return new CibaDeliveryJob
        {
            DeliveryMode = payload.DeliveryMode,
            ClientId = openIdClient.ClientId,
            EndpointUrl = endpoint,
            ClientNotificationToken = payload.ClientNotificationToken,
            AuthReqId = authReqId,
        };
    }

    /// <inheritdoc />
    public async ValueTask<bool> DenyAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        string authReqId,
        CancellationToken cancellationToken
    )
    {
        var pendingOrNull = await GetPendingAsync(openIdContext, authReqId, cancellationToken);
        if (!pendingOrNull.HasValue)
            return false;

        var grantId = PersistedGrantService.CreateGrantId(
            openIdContext.Tenant.TenantId,
            OpenIdConstants.PersistedGrantTypes.Ciba,
            authReqId
        );

        // Only the call that decides a pending request notifies, so a concurrent decision sends no second notification,
        // and the notification commits with the decision. See ADR-1085 and ADR-1558.
        return await PersistedGrantService.UpdatePayloadAsync<CibaGrant>(
            openIdContext,
            grantId,
            stored =>
                stored.Payload.Status == DeviceAuthorizationStatus.Pending
                    ? new PersistedGrantUpdate<CibaGrant>
                    {
                        Payload = stored.Payload with { Status = DeviceAuthorizationStatus.Denied },
                        Jobs = CreateDenialJobs(openIdClient, authReqId, stored.Payload),
                    }
                    : null,
            cancellationToken
        );
    }

    private static async ValueTask<bool> IsSubjectValidAsync(
        OpenIdContext openIdContext,
        OpenIdClient openIdClient,
        SubjectAuthentication subjectAuthentication,
        CancellationToken cancellationToken
    )
    {
        var operationDisposition = new OperationDisposition<IOpenIdError>();

        // The approval happens outside a protocol request, so there is no request to validate against, and the
        // authentication age the authorization request enforced is not checked again.
        var validateCommand = new ValidateSubjectAuthenticationCommand(
            openIdContext,
            openIdClient,
            OpenIdRequest: null,
            subjectAuthentication,
            operationDisposition,
            EnforceAuthenticationAge: false
        );
        await openIdContext.Mediator.SendAsync(validateCommand, cancellationToken);

        return !operationDisposition.HasError;
    }

    private async ValueTask<CibaGrant?> GetPendingAsync(
        OpenIdContext openIdContext,
        string authReqId,
        CancellationToken cancellationToken
    )
    {
        var grantId = PersistedGrantService.CreateGrantId(
            openIdContext.Tenant.TenantId,
            OpenIdConstants.PersistedGrantTypes.Ciba,
            authReqId
        );

        var persistedGrantOrNull = await PersistedGrantService.GetOrDefaultAsync<CibaGrant>(
            openIdContext,
            grantId,
            cancellationToken
        );

        if (persistedGrantOrNull is not { Status: PersistedGrantStatus.Active } persistedGrant)
            return null;

        return persistedGrant.Payload.Status == DeviceAuthorizationStatus.Pending
            ? persistedGrant.Payload
            : null;
    }
}
