// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using NCode.Buffers;
using NCode.Identity.AspNetCore;
using NCode.Identity.OpenId.Authentication.Sessions;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Tenants;
using NCode.Jose;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// Provides what every endpoint handler of the interactive surface does the same way: it authenticates the session
/// cookie, builds a page's document in the request's locale and the tenant's branding, and redirects between the
/// surface's pages.
/// </summary>
internal abstract class BaseInteractiveEndpointHandler(
    IConnectionResolver connectionResolver,
    ISessionService sessionService,
    IAntiforgery antiforgery,
    SinglePageBundle<InteractiveBundleShell> bundle,
    InteractiveSurfacePaths surfacePaths,
    ITenantEnvironmentCatalog tenantEnvironmentCatalog,
    InteractiveLocaleSelector localeSelector
)
{
    /// <summary>
    /// The name of the query value a page reads back to show its error message.
    /// </summary>
    protected const string ErrorQueryName = "error";

    /// <summary>
    /// The name of the query value a page reads back to show its status message.
    /// </summary>
    protected const string StatusQueryName = "status";

    /// <summary>
    /// The name of the query value and the form field that carry the handle of a flow.
    /// </summary>
    protected const string FlowQueryName = InteractiveAuthenticationPageRenderer.FlowFieldName;

    /// <summary>
    /// The name of the query value and the form field that carry the return URL.
    /// </summary>
    protected const string ReturnUrlName = InteractiveAuthenticationPageRenderer.ReturnUrlFieldName;

    /// <summary>
    /// Creates the response of a page of a host that has no built bundle.
    /// </summary>
    /// <returns>The <c>503</c> response.</returns>
    private static ContentHttpResult BundleMissingResult() =>
        TypedResults.Content(
            "The interactive login bundle is not available. Build the 'apps/auth' surface and configure "
                + "'InteractiveAuthentication:BundleRootPath' to its 'dist' directory.",
            "text/plain",
            contentEncoding: SecureEncoding.UTF8,
            statusCode: StatusCodes.Status503ServiceUnavailable
        );

    /// <summary>
    /// Gets the resolver of the connection an end user signed in through.
    /// </summary>
    protected IConnectionResolver ConnectionResolver { get; } = connectionResolver;

    /// <summary>
    /// Gets the service that validates the session a cookie names.
    /// </summary>
    protected ISessionService SessionService { get; } = sessionService;

    /// <summary>
    /// Gets the builder of the addresses of the surface's pages.
    /// </summary>
    protected InteractiveSurfacePaths SurfacePaths { get; } = surfacePaths;

    /// <summary>
    /// Gets the selector of the locale a page renders in.
    /// </summary>
    protected InteractiveLocaleSelector LocaleSelector { get; } = localeSelector;

    /// <summary>
    /// Gets the service that issues the antiforgery tokens of the surface's forms.
    /// </summary>
    private IAntiforgery Antiforgery { get; } = antiforgery;

    /// <summary>
    /// Gets the single-page bundle that draws the pages.
    /// </summary>
    private SinglePageBundle<InteractiveBundleShell> Bundle { get; } = bundle;

    /// <summary>
    /// Gets the catalog of the environment types, which the pages' branding names.
    /// </summary>
    private ITenantEnvironmentCatalog TenantEnvironmentCatalog { get; } = tenantEnvironmentCatalog;

    /// <summary>
    /// Resolves the connection that a principal signed in through.
    /// </summary>
    /// <param name="openIdContext">The context of the tenant and environment the request is for.</param>
    /// <param name="principal">The principal, whose connection claim names the connection.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The connection, or <see langword="null"/> when the principal names none that resolves.</returns>
    protected async ValueTask<ResolvedConnection?> ResolveConnectionAsync(
        OpenIdContext openIdContext,
        ClaimsPrincipal principal,
        CancellationToken cancellationToken
    )
    {
        var connectionId = principal.FindFirst(ConnectionClaimTypes.Connection)?.Value;
        if (string.IsNullOrEmpty(connectionId))
        {
            return null;
        }

        return await ConnectionResolver.GetByIdOrDefaultAsync(
            openIdContext,
            connectionId,
            cancellationToken
        );
    }

    /// <summary>
    /// Redirects to a page of the surface with the query values that are set, in a page that renders in the locale the
    /// form carried.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="surfacePath">The path of the page, relative to the surface.</param>
    /// <param name="languageTag">The language tag the form carried, or <see langword="null"/>.</param>
    /// <param name="query">The query values to carry, of which those without a value are left out.</param>
    /// <returns>The redirect to the page.</returns>
    protected RedirectHttpResult RedirectToSurfacePage(
        HttpContext httpContext,
        string surfacePath,
        string? languageTag,
        params (string Name, string? Value)[] query
    )
    {
        var url = SurfacePaths.GetSurfacePath(httpContext, surfacePath);
        var separator = '?';
        foreach (var (name, value) in query)
        {
            if (string.IsNullOrEmpty(value))
            {
                continue;
            }

            url += $"{separator}{name}={Uri.EscapeDataString(value)}";
            separator = '&';
        }

        var location = InteractiveLocaleSelector.AppendUiLocalesQuery(url, languageTag);
        return TypedResults.Redirect(location);
    }

    /// <summary>
    /// Authenticates the login cookie and requires the session it names to be active, so a cookie whose session has
    /// ended or been revoked serves nothing. A cookie without an active session is cleared and reported as no result.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The result of the login cookie, which succeeds only while its session is active.</returns>
    // See ADR-1229.
    protected async ValueTask<AuthenticateResult> AuthenticateSessionAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken
    )
    {
        var authenticateResult = await httpContext.AuthenticateAsync(
            InteractiveAuthenticationDefaults.CookieSchemeName
        );
        if (!authenticateResult.Succeeded)
        {
            return authenticateResult;
        }

        // The cookie serves the surface only while the session it names is active, so the cookie of an ended, revoked,
        // or blocked end user's session serves nothing.
        var sessionId = authenticateResult.Principal.FindFirst(JoseClaimNames.Payload.Sid)?.Value;
        var isSessionActive = false;
        if (!string.IsNullOrEmpty(sessionId))
        {
            var sessionOpenIdContext = httpContext.GetOpenIdContext();
            isSessionActive = await SessionService.ValidateAndTouchAsync(
                sessionOpenIdContext,
                sessionId,
                cancellationToken
            );
        }

        if (!isSessionActive)
        {
            await httpContext.SignOutAsync(InteractiveAuthenticationDefaults.CookieSchemeName);
            return AuthenticateResult.NoResult();
        }

        return authenticateResult;
    }

    /// <summary>
    /// Serves a page the single-page bundle draws entirely, and establishes the antiforgery token its forms echo back.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The page, or <c>503</c> when the host serves no bundle.</returns>
    protected async ValueTask<IResult> ServeBundleAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken
    )
    {
        IssueAntiforgeryTokens(httpContext);

        var shell = await Bundle.TryReadIndexAsync(cancellationToken);
        if (shell is null)
        {
            return BundleMissingResult();
        }

        var branding = ReadBranding(httpContext);
        var security = InteractivePageSecurity.Create(branding);
        var html = InteractiveHtmlResult.CreateBuffer();
        var frame = CreatePageFrame(httpContext, shell, branding, security);
        InteractiveAuthenticationPageRenderer.RenderBundlePage(html, frame);
        return new InteractiveHtmlResult(html, security.Policy);
    }

    /// <summary>
    /// Creates the document a page of the request's tenant is written into: the bundle when the host has one, the
    /// surface beneath the tenant as its base, the tenant's branding, the response's nonce and the locale the request
    /// selects.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="branding">The branding of the tenant.</param>
    /// <param name="security">The security policy of the page.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The document.</returns>
    protected async ValueTask<InteractivePageFrame> CreatePageFrameAsync(
        HttpContext httpContext,
        InteractiveBranding branding,
        InteractivePageSecurity security,
        CancellationToken cancellationToken
    )
    {
        var shell = await Bundle.TryReadIndexAsync(cancellationToken);
        return CreatePageFrame(httpContext, shell, branding, security);
    }

    /// <summary>
    /// Creates the document a page is written into from the bundle's shell.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="shell">The shell of the bundle, or <see langword="null"/> when the host has none.</param>
    /// <param name="branding">The branding of the tenant.</param>
    /// <param name="security">The security policy of the page.</param>
    /// <returns>The document.</returns>
    private InteractivePageFrame CreatePageFrame(
        HttpContext httpContext,
        InteractiveBundleShell? shell,
        InteractiveBranding branding,
        InteractivePageSecurity security
    )
    {
        var surfaceBase = SurfacePaths.GetSurfaceBase(httpContext);
        var locale = SelectLocale(httpContext);
        return new InteractivePageFrame(shell, surfaceBase, branding, security.Nonce, locale);
    }

    /// <summary>
    /// Reads the branding of the request's tenant, which is the one whose page the bundle themes itself for.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <returns>The branding of the tenant.</returns>
    // See ADR-1253.
    protected InteractiveBranding ReadBranding(HttpContext httpContext)
    {
        var settings = httpContext.GetOpenIdContext().Tenant.SettingsProvider.Collection;
        return InteractiveBranding.FromSettings(settings, TenantEnvironmentCatalog);
    }

    /// <summary>
    /// Selects the locale the page renders in, which is the locale the request prefers among those the tenant supports.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <returns>The locale the page renders in.</returns>
    // See ADR-1402.
    protected InteractiveLocale SelectLocale(HttpContext httpContext) =>
        SelectLocale(httpContext, languageTag: null);

    /// <summary>
    /// Selects the locale a mail is worded in, which is the locale of the page the end user saw rendered, as the form
    /// carried it in its language tag.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="languageTag">The language tag the form carried, or <see langword="null"/>.</param>
    /// <returns>The locale the mail is worded in.</returns>
    protected InteractiveLocale SelectLocale(HttpContext httpContext, string? languageTag)
    {
        var settings = httpContext.GetOpenIdContext().Tenant.SettingsProvider.Collection;
        return LocaleSelector.Select(httpContext, settings, languageTag);
    }

    /// <summary>
    /// Issues the antiforgery tokens of a page: the cookie token and the request token its forms echo back, which a
    /// cookie that scripts can read carries as well.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <returns>The antiforgery tokens.</returns>
    protected AntiforgeryTokenSet IssueAntiforgeryTokens(HttpContext httpContext)
    {
        var tokens = Antiforgery.GetAndStoreTokens(httpContext);
        if (tokens.RequestToken is { Length: > 0 } requestToken)
        {
            // A JavaScript-readable cookie (not the HttpOnly antiforgery cookie) so the single-page form can echo the
            // request token back as a hidden field, which the antiforgery middleware then validates on POST.
            var cookieOptions = new CookieOptions
            {
                HttpOnly = false,
                Path = "/",
                SameSite = SameSiteMode.Strict,
                Secure = true,
            };
            httpContext.Response.Cookies.Append(
                InteractiveAuthenticationDefaults.AntiforgeryTokenCookieName,
                requestToken,
                cookieOptions
            );
        }

        return tokens;
    }

    /// <summary>
    /// Builds the address of the login page that returns to an address once the end user signs in.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="returnUrl">The address the login page returns to.</param>
    /// <returns>The address of the login page.</returns>
    protected string BuildLoginUrl(HttpContext httpContext, string returnUrl) =>
        $"{SurfacePaths.GetSurfacePath(httpContext, InteractiveAuthenticationDefaults.LoginPath)}?{ReturnUrlName}={Uri.EscapeDataString(returnUrl)}";

    /// <summary>
    /// Sends an anonymous request for an account page to the login page, which returns to the page it asked for. Both
    /// carry the request's <c>ui_locales</c>, so the login page and the page after it render in the same locale.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="returnSurfacePath">The path of the page the request asked for, relative to the surface.</param>
    /// <returns>The redirect to the login page.</returns>
    protected RedirectHttpResult RedirectToLogin(HttpContext httpContext, string returnSurfacePath)
    {
        var languageTag = LocaleSelector.GetCarriedLanguageTag(
            httpContext.Request.Query[InteractiveAuthenticationPageRenderer.UiLocalesFieldName]
        );
        var returnPath = SurfacePaths.GetSurfacePath(httpContext, returnSurfacePath);
        var returnUrl = InteractiveLocaleSelector.AppendUiLocalesQuery(returnPath, languageTag);
        var loginUrl = BuildLoginUrl(httpContext, returnUrl);
        var location = InteractiveLocaleSelector.AppendUiLocalesQuery(loginUrl, languageTag);
        return TypedResults.Redirect(location);
    }
}
