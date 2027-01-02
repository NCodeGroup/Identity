// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Frozen;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Primitives;
using NCode.Identity.AspNetCore;
using NCode.Identity.OpenId.Authentication.Connections;
using NCode.Identity.OpenId.Authentication.Interactive.Logging;
using NCode.Identity.OpenId.Authentication.Interactive.RedirectSignIn;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;

namespace NCode.Identity.OpenId.Authentication.Interactive;

// The redirect sign-in: the start and the callback of a connection whose sign-in method is redirect.
// See ADR-1562.
internal sealed partial class InteractiveAuthenticationEndpointHandler
{
    /// <summary>
    /// The name of the hidden field a self-posting page adds, so a post that still carries no cookie is refused instead
    /// of posted again.
    /// </summary>
    private const string RedirectSignInReplayField = "redirect_sign_in_replay";

    /// <summary>
    /// The value of the hidden replay field that marks a post as the self-post.
    /// </summary>
    private const string RedirectSignInReplayValue = "1";

    /// <summary>
    /// The callback named no redirect connection of the tenant.
    /// </summary>
    private const string UnknownConnectionReason = "unknown_connection";

    /// <summary>
    /// The callback's form post could not be read.
    /// </summary>
    private const string UnreadableFormReason = "unreadable_form";

    /// <summary>
    /// The self-post came back without the browser's cookie.
    /// </summary>
    private const string ReplayReason = "replay";

    /// <summary>
    /// The callback carried no single, non-empty state.
    /// </summary>
    private const string MissingStateReason = "missing_state";

    /// <summary>
    /// The callback carried no browser secret.
    /// </summary>
    private const string MissingCookieReason = "missing_cookie";

    /// <summary>
    /// No pending transaction matched the callback's state and browser secret.
    /// </summary>
    private const string NoTransactionReason = "no_transaction";

    /// <summary>
    /// Begins a redirect sign-in: it stores the pending transaction under a fresh state, binds it to the browser with
    /// the secret of the browser's cookie and redirects the browser to the connection's provider.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="openIdContext">The <see cref="OpenIdContext"/> associated with the current request.</param>
    /// <param name="connection">The connection the end user chose.</param>
    /// <param name="strategy">The redirect strategy of the connection.</param>
    /// <param name="offered">The connections offered for the sign-in, which carry the freshness the parked request asks
    /// for.</param>
    /// <param name="safeReturnUrl">The return URL, which is local to the server.</param>
    /// <param name="languageTag">The language tag the page carried, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The redirect to the provider, or to the login page when the provider cannot be reached.</returns>
    internal async ValueTask<IResult> BeginRedirectSignInAsync(
        HttpContext httpContext,
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        IRedirectConnectionStrategy strategy,
        SignInConnections offered,
        string safeReturnUrl,
        string? languageTag,
        CancellationToken cancellationToken
    )
    {
        var cookieManager = new InteractiveSessionCookieManager(SurfacePaths);
        var browserSecret = cookieManager.GetRequestCookie(
            httpContext,
            InteractiveAuthenticationDefaults.RedirectSignInCookieName
        );
        if (string.IsNullOrEmpty(browserSecret))
        {
            browserSecret = RedirectSignInTransactions.CreateBrowserSecret();
        }

        var state = RedirectSignInTransactions.CreateState();
        var context = new RedirectSignInBeginContext
        {
            OpenIdContext = openIdContext,
            Connection = connection,
            CallbackUri = BuildCallbackUri(openIdContext, connection.Name),
            State = state,
            ForceAuthentication = offered.ForceAuthentication,
            MaxAge = offered.MaxAge,
        };

        RedirectSignInStart start;
        try
        {
            start = await strategy.BeginAsync(context, cancellationToken);
        }
        catch (InvalidOperationException exception)
        {
            Logger.RedirectSignInBeginFailed(exception, connection.Name);
            var failedRedirect = BuildLoginRedirect(
                httpContext,
                safeReturnUrl,
                ConnectionFailedCode,
                languageTag
            );
            return TypedResults.Redirect(failedRedirect);
        }

        var lifetime = Options.Value.RedirectSignInLifetime;
        var transaction = new RedirectSignInTransaction(
            connection.ConnectionId,
            safeReturnUrl,
            languageTag,
            start.KeptState
        );
        var expiresWhen = TimeProvider.GetUtcNow().Add(lifetime);
        await RedirectSignInTransactions.StoreAsync(
            openIdContext.Tenant.TenantId,
            state,
            browserSecret,
            transaction,
            expiresWhen,
            cancellationToken
        );

        var cookieOptions = new CookieOptions
        {
            Secure = true,
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            MaxAge = lifetime,
        };
        cookieManager.AppendResponseCookie(
            httpContext,
            InteractiveAuthenticationDefaults.RedirectSignInCookieName,
            browserSecret,
            cookieOptions
        );
        return TypedResults.Redirect(start.RedirectUri);
    }

    /// <summary>
    /// Begins a sign-in through the redirect connection the route names.
    /// </summary>
    /// <param name="httpContext">The request that begins the sign-in.</param>
    /// <param name="name">The name of the redirect connection, from the route.</param>
    /// <param name="returnUrl">The address to return to once the sign-in completes, when it is local.</param>
    /// <param name="uiLocales">The language tags the page carried, which the provider's page is asked to use.</param>
    /// <returns>
    /// The redirect to the provider, or the redirect back to the login page when the connection is unavailable or
    /// cannot begin.
    /// </returns>
    public async ValueTask<IResult> PostConnectionStartAsync(
        HttpContext httpContext,
        [FromRoute] string name,
        [FromForm(Name = ReturnUrlName)] string? returnUrl,
        [FromForm(Name = InteractiveAuthenticationPageRenderer.UiLocalesFieldName)]
            string? uiLocales
    )
    {
        var safeReturnUrl = ResolveSafeReturnUrl(httpContext, returnUrl);
        var languageTag = LocaleSelector.GetCarriedLanguageTag(uiLocales);
        var cancellationToken = httpContext.RequestAborted;
        var openIdContext = httpContext.GetOpenIdContext();

        var offered = await GetOfferedAsync(httpContext, safeReturnUrl, cancellationToken);
        var selection = await SignInConnectionService.SelectRedirectAsync(
            openIdContext,
            safeReturnUrl,
            name,
            cancellationToken
        );
        if (
            selection.Connection is not { } connection
            || connection.Strategy is not IRedirectConnectionStrategy strategy
        )
        {
            var unavailableRedirect = BuildLoginRedirect(
                httpContext,
                safeReturnUrl,
                ConnectionUnavailableCode,
                languageTag
            );
            return TypedResults.Redirect(unavailableRedirect);
        }

        return await BeginRedirectSignInAsync(
            httpContext,
            openIdContext,
            connection,
            strategy,
            offered,
            safeReturnUrl,
            languageTag,
            cancellationToken
        );
    }

    /// <summary>
    /// Completes a sign-in from the provider's redirect.
    /// </summary>
    /// <param name="httpContext">The callback's request.</param>
    /// <param name="name">The name of the connection the callback belongs to, from the route.</param>
    /// <returns>The page or redirect that answers the browser.</returns>
    public ValueTask<IResult> GetConnectionCallbackAsync(
        HttpContext httpContext,
        [FromRoute] string name
    ) => CompleteRedirectSignInAsync(httpContext, name, isPost: false, httpContext.RequestAborted);

    /// <summary>
    /// Completes a sign-in from the provider's form post, for a strategy that accepts one.
    /// </summary>
    /// <param name="httpContext">The callback's request.</param>
    /// <param name="name">The name of the connection the callback belongs to, from the route.</param>
    /// <returns>The page or redirect that answers the browser.</returns>
    public ValueTask<IResult> PostConnectionCallbackAsync(
        HttpContext httpContext,
        [FromRoute] string name
    ) => CompleteRedirectSignInAsync(httpContext, name, isPost: true, httpContext.RequestAborted);

    /// <summary>
    /// Completes a redirect sign-in from the provider's callback, whether it arrived by redirect or by form post.
    /// </summary>
    /// <param name="httpContext">The callback's request.</param>
    /// <param name="name">The name of the connection the callback belongs to.</param>
    /// <param name="isPost">Whether the provider delivered the callback by form post.</param>
    /// <param name="cancellationToken">The token that cancels the work.</param>
    /// <returns>The page or redirect that answers the browser.</returns>
    private async ValueTask<IResult> CompleteRedirectSignInAsync(
        HttpContext httpContext,
        string name,
        bool isPost,
        CancellationToken cancellationToken
    )
    {
        var openIdContext = httpContext.GetOpenIdContext();

        var routed = await ConnectionResolver.GetByNameOrDefaultAsync(
            openIdContext,
            name,
            cancellationToken
        );
        if (routed is null || routed.Strategy is not IRedirectConnectionStrategy strategy)
        {
            return CreateSignInExpiredPage(httpContext, name, UnknownConnectionReason);
        }

        if (isPost && !strategy.AcceptsFormPost)
        {
            Logger.RedirectSignInMethodRefused(name);
            return TypedResults.StatusCode(StatusCodes.Status405MethodNotAllowed);
        }

        var cookieManager = new InteractiveSessionCookieManager(SurfacePaths);
        var browserSecret = cookieManager.GetRequestCookie(
            httpContext,
            InteractiveAuthenticationDefaults.RedirectSignInCookieName
        );
        var hasCookie = !string.IsNullOrEmpty(browserSecret);

        List<KeyValuePair<string, StringValues>> values;
        if (isPost)
        {
            var form = await httpContext.Request.TryReadFormAsync(cancellationToken);
            if (form is null)
            {
                return CreateSignInExpiredPage(httpContext, name, UnreadableFormReason);
            }

            values = form.ToList();
        }
        else
        {
            values = httpContext.Request.Query.ToList();
        }

        // A posted response crosses sites, so the browser sends no Lax cookie with it: the surface posts the same
        // fields once from its own origin.
        if (isPost && !hasCookie)
        {
            var isReplay = values.Any(value =>
                string.Equals(value.Key, RedirectSignInReplayField, StringComparison.Ordinal)
                && value.Value.Count == 1
                && string.Equals(
                    value.Value[0],
                    RedirectSignInReplayValue,
                    StringComparison.Ordinal
                )
            );
            return isReplay
                ? CreateSignInExpiredPage(httpContext, name, ReplayReason)
                : CreateSelfPostPage(httpContext, values);
        }

        var stateValues = values
            .Where(value =>
                string.Equals(value.Key, strategy.StateParameterName, StringComparison.Ordinal)
            )
            .SelectMany(value => value.Value)
            .ToList();
        if (stateValues.Count != 1 || stateValues[0] is not { Length: > 0 } state)
        {
            return CreateSignInExpiredPage(httpContext, name, MissingStateReason);
        }

        if (string.IsNullOrEmpty(browserSecret))
        {
            return CreateSignInExpiredPage(httpContext, name, MissingCookieReason);
        }

        var transaction = await RedirectSignInTransactions.TakeAsync(
            openIdContext.Tenant.TenantId,
            state,
            browserSecret,
            cancellationToken
        );
        if (transaction is null)
        {
            return CreateSignInExpiredPage(httpContext, name, NoTransactionReason);
        }

        var safeReturnUrl = ResolveSafeReturnUrl(httpContext, transaction.ReturnUrl);
        var languageTag = transaction.LanguageTag;
        var selection = await SignInConnectionService.SelectRedirectAsync(
            openIdContext,
            safeReturnUrl,
            name,
            cancellationToken
        );
        if (
            selection.Connection is not { } connection
            || !string.Equals(
                connection.ConnectionId,
                transaction.ConnectionId,
                StringComparison.Ordinal
            )
            || !string.Equals(
                routed.ConnectionId,
                transaction.ConnectionId,
                StringComparison.Ordinal
            )
        )
        {
            Logger.RedirectSignInConnectionUnavailable(name);
            var refusedRedirect = BuildLoginRedirect(
                httpContext,
                safeReturnUrl,
                ConnectionUnavailableCode,
                languageTag
            );
            return TypedResults.Redirect(refusedRedirect);
        }

        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in values)
        {
            if (string.Equals(key, RedirectSignInReplayField, StringComparison.Ordinal))
            {
                continue;
            }

            if (value.Count != 1)
            {
                Logger.RedirectSignInRefused(
                    connection.Name,
                    RedirectSignInFailureReasons.InvalidResponse
                );
                var repeatedRedirect = BuildLoginRedirect(
                    httpContext,
                    safeReturnUrl,
                    ConnectionFailedCode,
                    languageTag
                );
                return TypedResults.Redirect(repeatedRedirect);
            }

            parameters[key] = value.ToString();
        }

        var completeContext = new RedirectSignInCompleteContext
        {
            OpenIdContext = openIdContext,
            Connection = connection,
            CallbackUri = BuildCallbackUri(openIdContext, connection.Name),
            KeptState = transaction.KeptState,
            Parameters = parameters.ToFrozenDictionary(StringComparer.Ordinal),
        };
        RedirectSignInResult result;
        try
        {
            result = await strategy.CompleteAsync(completeContext, cancellationToken);
        }
        catch (InvalidOperationException exception)
        {
            Logger.RedirectSignInCompleteFailed(exception, connection.Name);
            var completeFailedRedirect = BuildLoginRedirect(
                httpContext,
                safeReturnUrl,
                ConnectionFailedCode,
                languageTag
            );
            return TypedResults.Redirect(completeFailedRedirect);
        }

        if (!result.IsSuccess)
        {
            Logger.RedirectSignInRefused(connection.Name, result.FailureReason);
            var failedRedirect = BuildLoginRedirect(
                httpContext,
                safeReturnUrl,
                ConnectionFailedCode,
                languageTag
            );
            return TypedResults.Redirect(failedRedirect);
        }

        var principal = await UpstreamPrincipalFactory.CreateAsync(
            openIdContext,
            connection,
            result.Identity,
            InteractiveAuthenticationDefaults.CookieSchemeName,
            cancellationToken
        );
        var finalized = await FinalizeSignInAsync(
            httpContext,
            openIdContext,
            connection,
            principal,
            safeReturnUrl,
            languageTag,
            cancellationToken
        );

        // The provider's redirect is a navigation from its site, so the pending sign-in's cookie travels only with a
        // navigation the surface starts itself.
        if (
            HttpMethods.IsGet(httpContext.Request.Method)
            && finalized is RedirectHttpResult redirect
            && IsSecondFactorPage(httpContext, redirect.Url)
        )
        {
            return CreateRefreshPage(httpContext, redirect.Url);
        }

        return finalized;
    }

    /// <summary>
    /// Determines whether a redirect's address is one of the pages of the surface that hold a sign-in for its second
    /// factor: the code page, the chooser and the enrollment page.
    /// </summary>
    /// <param name="httpContext">The request that names the surface's base path.</param>
    /// <param name="url">The address the sign-in redirects to.</param>
    /// <returns><see langword="true"/> when the address is one of those pages, with or without a query or
    /// fragment.</returns>
    private bool IsSecondFactorPage(HttpContext httpContext, string url)
    {
        foreach (
            var surfacePath in new[]
            {
                InteractiveAuthenticationDefaults.LoginCodePath,
                InteractiveAuthenticationDefaults.LoginSecondFactorPath,
                InteractiveAuthenticationDefaults.LoginEnrollPath,
            }
        )
        {
            var path = SurfacePaths.GetSurfacePath(httpContext, surfacePath);
            if (
                url.StartsWith(path, StringComparison.Ordinal)
                && (url.Length == path.Length || url[path.Length] is '?' or '#')
            )
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Builds the address the provider redirects back to: the tenant's stored issuer, so it never depends on the
    /// request's host, then the connection's callback path.
    /// </summary>
    /// <param name="openIdContext">The context that holds the tenant.</param>
    /// <param name="connectionName">The name of the connection.</param>
    /// <returns>The absolute callback address.</returns>
    private static string BuildCallbackUri(OpenIdContext openIdContext, string connectionName) =>
        openIdContext.Tenant.Issuer.TrimEnd('/')
        + InteractiveConnectionPaths.GetCallbackPath(connectionName);

    /// <summary>
    /// Creates the frame of a page that is served outside the single-page shell, with a fresh security policy.
    /// </summary>
    /// <param name="httpContext">The request the page answers.</param>
    /// <param name="security">The security policy and nonce the page must be served with.</param>
    /// <returns>The frame the renderer writes the page into.</returns>
    private InteractivePageFrame CreateStandalonePageFrame(
        HttpContext httpContext,
        out InteractivePageSecurity security
    )
    {
        var branding = ReadBranding(httpContext);
        security = InteractivePageSecurity.Create(branding);
        var surfaceBase = SurfacePaths.GetSurfaceBase(httpContext);
        var locale = SelectLocale(httpContext);
        return new InteractivePageFrame(Shell: null, surfaceBase, branding, security.Nonce, locale);
    }

    /// <summary>
    /// Answers a callback that cannot complete with the sign-in-expired page, and logs why.
    /// </summary>
    /// <param name="httpContext">The callback's request.</param>
    /// <param name="connectionName">The connection name the callback carried.</param>
    /// <param name="reason">The short reason the callback could not complete.</param>
    /// <returns>The page, with status 400.</returns>
    private IResult CreateSignInExpiredPage(
        HttpContext httpContext,
        string connectionName,
        string reason
    )
    {
        Logger.RedirectSignInCallbackUnexplained(connectionName, reason);

        var frame = CreateStandalonePageFrame(httpContext, out var security);
        var html = InteractiveHtmlResult.CreateBuffer();
        InteractiveAuthenticationPageRenderer.RenderErrorPage(
            html,
            frame,
            SignInExpiredCode,
            frame.Locale.Messages.SignInExpiredError
        );
        httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
        return new InteractiveHtmlResult(html, security.Policy);
    }

    /// <summary>
    /// Creates a page that sends the browser on to an address by a navigation the surface starts itself, so the browser
    /// sends its cookies.
    /// </summary>
    /// <param name="httpContext">The request the page answers.</param>
    /// <param name="href">The address to navigate to.</param>
    /// <returns>The refresh page.</returns>
    private IResult CreateRefreshPage(HttpContext httpContext, string href)
    {
        var frame = CreateStandalonePageFrame(httpContext, out var security);
        var html = InteractiveHtmlResult.CreateBuffer();
        InteractiveAuthenticationPageRenderer.RenderRefreshPage(html, frame, href);
        return new InteractiveHtmlResult(html, security.Policy);
    }

    /// <summary>
    /// Creates a page whose form posts the callback's values back to the same address, so the post carries the
    /// browser's cookie, and marks the post with the replay field.
    /// </summary>
    /// <param name="httpContext">The callback's request.</param>
    /// <param name="values">The form values the provider posted.</param>
    /// <returns>The self-posting page, whose security policy allows its one script and any form action.</returns>
    private IResult CreateSelfPostPage(
        HttpContext httpContext,
        List<KeyValuePair<string, StringValues>> values
    )
    {
        var fields = new List<KeyValuePair<string, string>>();
        foreach (var (key, value) in values)
        {
            foreach (var single in value)
            {
                var field = KeyValuePair.Create(key, single ?? string.Empty);
                fields.Add(field);
            }
        }

        var replayField = KeyValuePair.Create(RedirectSignInReplayField, RedirectSignInReplayValue);
        fields.Add(replayField);

        var request = httpContext.Request;
        var action = request.PathBase.Add(request.Path).ToString();

        var frame = CreateStandalonePageFrame(httpContext, out var security);
        var html = InteractiveHtmlResult.CreateBuffer();
        InteractiveAuthenticationPageRenderer.RenderSelfPostPage(html, frame, action, fields);

        // The page's one script is the self-post script, and its form posts to a callback that redirects on.
        var policy = new HtmlPageSecurityPolicy
        {
            Directives =
            [
                new ContentSecurityPolicyDirective(
                    ContentSecurityPolicyDirectives.ScriptSrc,
                    InteractiveAuthenticationPageRenderer.SelfPostScriptSource
                ),
                .. security.Policy.Directives.Where(directive =>
                    directive.Name != ContentSecurityPolicyDirectives.ScriptSrc
                ),
            ],
            AllowsAnyFormAction = true,
        };
        return new InteractiveHtmlResult(html, policy);
    }
}
