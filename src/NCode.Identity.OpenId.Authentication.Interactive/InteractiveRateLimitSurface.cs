// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using Microsoft.AspNetCore.Http;
using NCode.Identity.AspNetCore;
using NCode.Identity.OpenId.Authentication.RateLimiting;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.RateLimiting;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// The <c>interactive-authentication</c> rate-limit surface of the interactive sign-in and consent surface: a request's
/// limits are counted in the scope of the tenant the environment gate resolved, the same scope and counters as the
/// protocol endpoints', and a refused page navigation is answered with a page a browser shows, under the surface's
/// content security policy. A refused request that is not a page navigation, such as the bundle's own API call, or that
/// carries no <c>Sec-Fetch-Mode</c>, as a client that sends no Fetch Metadata does, gets the gate's problem document.
/// </summary>
/// <param name="scopes">The provider of a request's tenant scope.</param>
/// <param name="surfacePaths">The paths of the surface, whose base the page's relative URLs resolve against.</param>
/// <param name="tenantEnvironmentCatalog">The catalog of the tenant environment types, which the tenant's branding
/// reads.</param>
/// <param name="localeSelector">The selector of the locale the page renders in.</param>
// See ADR-1246 and ADR-1256.
internal sealed class InteractiveRateLimitSurface(
    ITenantRateLimitScopeProvider scopes,
    InteractiveSurfacePaths surfacePaths,
    ITenantEnvironmentCatalog tenantEnvironmentCatalog,
    InteractiveLocaleSelector localeSelector
) : IRateLimitSurface
{
    /// <summary>
    /// Gets the provider of a request's tenant scope.
    /// </summary>
    private ITenantRateLimitScopeProvider Scopes { get; } = scopes;

    /// <summary>
    /// Gets the paths of the surface, whose base the page's relative URLs resolve against.
    /// </summary>
    private InteractiveSurfacePaths SurfacePaths { get; } = surfacePaths;

    /// <summary>
    /// Gets the catalog of the tenant environment types, which the tenant's branding reads.
    /// </summary>
    private ITenantEnvironmentCatalog TenantEnvironmentCatalog { get; } = tenantEnvironmentCatalog;

    /// <summary>
    /// Gets the selector of the locale the page renders in.
    /// </summary>
    private InteractiveLocaleSelector LocaleSelector { get; } = localeSelector;

    /// <inheritdoc />
    public string Name => OpenIdRateLimitSurfaces.InteractiveAuthentication;

    /// <inheritdoc />
    public ValueTask<RateLimitScope?> GetScopeAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken
    )
    {
        // The environment gate publishes the context; without it the request has no tenant to count in.
        var feature = httpContext.Features.Get<IOpenIdContextFeature>();
        var scope = feature is null ? null : Scopes.GetScope(feature.OpenIdContext);
        return ValueTask.FromResult(scope);
    }

    /// <inheritdoc />
    public IResult? GetRefusalBody(HttpContext httpContext, TimeSpan retryAfter)
    {
        // Every browser that renders the page sends Sec-Fetch-Mode, so a request without it is a client that reads the
        // problem document, unlike the BFF's reload page, which a cookieless navigation without it must still reach.
        if (httpContext.Request.IsNavigation() is not true)
            return null;

        var feature = httpContext.Features.Get<IOpenIdContextFeature>();
        return feature is null ? null : CreatePage(httpContext, feature.OpenIdContext);
    }

    /// <summary>
    /// Creates the page a browser shows for a refused page navigation: a standalone page in the tenant's branding and
    /// the locale the request selects, under the surface's content security policy.
    /// </summary>
    /// <param name="httpContext">The <see cref="HttpContext"/> of the request.</param>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> of the request, whose tenant's settings select the
    /// branding and the locale.</param>
    /// <returns>The <see cref="IResult"/> that writes the page.</returns>
    private InteractiveHtmlResult CreatePage(HttpContext httpContext, OpenIdContext openIdContext)
    {
        var settings = openIdContext.Tenant.SettingsProvider.Collection;
        var branding = InteractiveBranding.FromSettings(settings, TenantEnvironmentCatalog);
        var locale = LocaleSelector.Select(httpContext, settings);
        var security = InteractivePageSecurity.Create(branding);
        var surfaceBase = SurfacePaths.GetSurfaceBase(httpContext);
        var frame = new InteractivePageFrame(
            Shell: null,
            surfaceBase,
            branding,
            security.Nonce,
            locale
        );

        var html = InteractiveHtmlResult.CreateBuffer();
        InteractiveAuthenticationPageRenderer.RenderTooManyRequestsPage(html, frame);
        return new InteractiveHtmlResult(html, security.Policy);
    }
}
