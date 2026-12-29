// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using NCode.Identity.AspNetCore;
using NCode.Identity.OpenId.Authentication.Admission;
using NCode.Identity.OpenId.Authentication.Endpoints.Authorization;
using NCode.Identity.OpenId.Authentication.Endpoints.BackchannelAuthentication;
using NCode.Identity.OpenId.Authentication.Endpoints.CheckSession;
using NCode.Identity.OpenId.Authentication.Endpoints.Continue;
using NCode.Identity.OpenId.Authentication.Endpoints.DeviceAuthorization;
using NCode.Identity.OpenId.Authentication.Endpoints.Discovery;
using NCode.Identity.OpenId.Authentication.Endpoints.EndSession;
using NCode.Identity.OpenId.Authentication.Endpoints.Introspection;
using NCode.Identity.OpenId.Authentication.Endpoints.Jwks;
using NCode.Identity.OpenId.Authentication.Endpoints.PushedAuthorization;
using NCode.Identity.OpenId.Authentication.Endpoints.Registration;
using NCode.Identity.OpenId.Authentication.Endpoints.Revocation;
using NCode.Identity.OpenId.Authentication.Endpoints.Token;
using NCode.Identity.OpenId.Authentication.Endpoints.UserInfo;
using NCode.Identity.OpenId.Authentication.Metrics;
using NCode.Identity.OpenId.Authentication.RateLimiting;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Registration.AspNetCore;

namespace NCode.Identity.OpenId.Authentication.Endpoints;

/// <summary>
/// The route group for the OpenID protocol endpoints, mounted under the tenant route the configured tenant-resolution
/// strategy declares (for example <c>/{tenantId}</c>, a fixed path such as <c>/identity</c>, or the empty route of a
/// single tenant served at the root). Each endpoint's own route (for example <c>/oauth2/token</c>) is relative to that
/// tenant route, so a tenant's discovery document is served beneath its issuer as OpenID Connect Discovery requires.
/// Grouping also scopes the shared pipeline to the OpenID endpoints: the gates that run before an endpoint binds its
/// parameters, among them the <see cref="OpenIdEnvironmentGate"/> that materializes the request environment, and the
/// filters that wrap the endpoint, among them the <see cref="OpenIdEnvironmentEndpointFilter"/> that opens the resolved
/// tenant's ambient scope and the <see cref="OpenIdExceptionEndpointFilter"/> that renders exceptions as standard
/// OpenID error responses. <c>MapEndpointGroups()</c> limits the group by the <c>openid</c> rate-limit surface, its
/// name, after its own gates. The group declares the protocol endpoints it contains by invoking each endpoint family's
/// own registration, which adds the endpoint provider and the services it depends on. Its endpoints have confidential
/// bodies, so HTTP logging never writes their request or response bodies.
/// </summary>
// See ADR-1246.
internal sealed class OpenIdEndpointGroup : IEndpointGroup
{
    /// <summary>
    /// The <see cref="IEndpointGroup.Name"/> of the OpenID protocol group, which is the name of the rate-limit surface
    /// <c>MapEndpointGroups()</c> limits the group by.
    /// </summary>
    public const string GroupName = OpenIdRateLimitSurfaces.OpenId;

    /// <inheritdoc />
    public string Name => GroupName;

    /// <inheritdoc />
    public RoutePattern GetPrefix(IServiceProvider serviceProvider)
    {
        var tenantResolver = serviceProvider.GetRequiredService<ITenantResolver>();
        return tenantResolver.GetTenantRoute();
    }

    /// <inheritdoc />
    public void ConfigureRoutes(RouteGroupBuilder group)
    {
        // Every protocol endpoint's body can carry a credential or personal data, so HTTP logging never writes one
        // (ADR-1503).
        group.WithConfidentialBodies();

        // The gates run in order before the endpoint binds its parameters, and the rate-limit gate that
        // MapEndpointGroups adds runs after them. The metrics gate is first, so every request, a refused one included,
        // is tagged with its endpoint, and the interaction-id gate is next, so every response carries the
        // x-fapi-interaction-id header. The environment gate resolves the tenant the rate limits count in, and the
        // admission gate sheds a request under load before any rate limit counts it. A refusal from a gate is answered
        // before any endpoint work and is not audited as a protocol error, so an attacker flooding the endpoints does
        // not flood the audit log.
        group
            .AddEndpointGate<RouteGroupBuilder, OpenIdMetricsGate>()
            .AddEndpointGate<RouteGroupBuilder, FapiInteractionIdGate>()
            .AddEndpointGate<RouteGroupBuilder, OpenIdEnvironmentGate>()
            .AddEndpointGate<RouteGroupBuilder, AdmissionEndpointGate>();

        // The environment filter is outermost, so the ambient tenant scope it opens is still active while the exception
        // filter renders an error. The usage filter records the tenant's usage once the endpoint has run.
        group.AddEndpointFilter<RouteGroupBuilder, OpenIdEnvironmentEndpointFilter>();
        group.AddEndpointFilter<RouteGroupBuilder, TenantUsageEndpointFilter>();
        group.AddEndpointFilter<RouteGroupBuilder, OpenIdExceptionEndpointFilter>();
    }

    /// <inheritdoc />
    public void ConfigureServices(IEndpointGroupBuilder builder)
    {
        builder.AddAuthorizationEndpoint();
        builder.AddContinueEndpoint();
        builder.AddBackchannelAuthenticationEndpoint();
        builder.AddDeviceAuthorizationEndpoint();
        builder.AddPushedAuthorizationRequestEndpoint();
        builder.AddDiscoveryEndpoint();
        builder.AddJwksEndpoint();
        builder.AddTokenEndpoint();
        builder.AddRevocationEndpoint();
        builder.AddIntrospectionEndpoint();
        builder.AddUserInfoEndpoint();
        builder.AddEndSessionEndpoint();
        builder.AddCheckSessionEndpoint();
        builder.AddClientRegistrationEndpoint();
    }
}
