// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using NCode.Identity.Dispatch;

namespace NCode.Identity.OpenId.Authentication.Endpoints.BackchannelAuthentication.Delivery;

/// <summary>
/// A self-contained, serializable description of a single CIBA client notification to deliver to a client's
/// <c>client_notification_endpoint</c>: the completion ping (ping delivery), the tokens (push delivery) or the error
/// payload of a denied request. It is handed to the <see cref="NCode.Identity.Dispatch.IJobDispatcher"/> so delivery is
/// retried out of band and can be routed through a durable or distributed dispatcher adapter. The job carries
/// identifiers only: the <see cref="CibaDeliveryJobHandler"/> issues the tokens of a push delivery when it delivers, so
/// a persisted job holds no token and a token exists only for an approval that committed.
/// </summary>
internal sealed record CibaDeliveryJob : IDispatchJob
{
    /// <summary>
    /// Gets the delivery mode this notification serves, one of
    /// <see cref="OpenIdProtocol.BackchannelTokenDeliveryModes"/> (<c>ping</c> or <c>push</c>). It is informational,
    /// used for diagnostics.
    /// </summary>
    public required string DeliveryMode { get; init; }

    /// <summary>
    /// Gets the identifier of the tenant of the request, whose context the handler delivers in.
    /// </summary>
    public required string TenantId { get; init; }

    /// <summary>
    /// Gets the identifier of the client the notification is delivered to, used to resolve the client and for
    /// diagnostics.
    /// </summary>
    public required string ClientId { get; init; }

    /// <summary>
    /// Gets the client's <c>client_notification_endpoint</c> the notification is <c>POST</c>ed to.
    /// </summary>
    public required string EndpointUrl { get; init; }

    /// <summary>
    /// Gets the <c>client_notification_token</c> presented as a bearer credential on the notification, or <c>null</c>
    /// when the client registered none.
    /// </summary>
    public string? ClientNotificationToken { get; init; }

    /// <summary>
    /// Gets the <c>auth_req_id</c> of the completed backchannel authentication request.
    /// </summary>
    public required string AuthReqId { get; init; }

    /// <summary>
    /// Gets the error code of the push error payload delivered for a request that was not approved, such as
    /// <c>access_denied</c>, or <c>null</c> for a ping or a token delivery.
    /// </summary>
    public string? Error { get; init; }
}
