// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NCode.Buffers;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Errors;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// The second factors a password check offers an account, or whether the account enrolls one during the sign-in.
/// </summary>
/// <param name="Factors">The factors the end user chooses from, which are empty when the password completes the
/// sign-in, or <see langword="null"/> when the connection requires a second factor that the account cannot
/// complete.</param>
/// <param name="RequiresEnrollment">Whether the connection requires a second factor and the account holds no
/// authenticator, so the end user enrolls a kind during the sign-in.</param>
// See ADR-1566 decision 8.
internal readonly record struct InteractiveSecondFactorSelection(
    IReadOnlyList<IInteractiveSecondFactor>? Factors,
    bool RequiresEnrollment
);

// The enrollment of a second factor during a sign-in that requires one. See ADR-1566 decision 8.
internal sealed partial class InteractiveAuthenticationEndpointHandler
{
    /// <summary>
    /// Begins the enrollment during a sign-in whose connection requires a second factor that the account does not hold.
    /// The end user is sent to the enrollment page with the kinds the account can enroll, or the sign-in is refused
    /// with <c>access_denied</c> when there is none.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="openIdContext">The context of the tenant and environment the request is for.</param>
    /// <param name="connection">The connection the end user signs in through.</param>
    /// <param name="principal">The principal whose password is verified.</param>
    /// <param name="safeReturnUrl">The return URL the end user continues to once the sign-in completes.</param>
    /// <param name="languageTag">The language tag the form carried, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The redirect to the enrollment page or the refusal of the sign-in.</returns>
    // See ADR-1566 decision 8.
    private async ValueTask<IResult> BeginSignInEnrollmentAsync(
        HttpContext httpContext,
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        ClaimsPrincipal principal,
        string safeReturnUrl,
        string? languageTag,
        CancellationToken cancellationToken
    )
    {
        var bindingId = BinaryTextEncoding.CreateRandomString(32, BinaryTextFormat.Base64UrlStrict);
        InteractiveLocale? locale = null;
        var kinds = new List<string>();
        foreach (var enroller in SecondFactorEnrollers.All)
        {
            var isEnabled =
                SecondFactorCatalog.TryGet(enroller.Kind, out var factor)
                && factor.IsStandalone
                && factor.IsEnabled(connection);
            if (!isEnabled)
                continue;

            locale ??= SelectLocale(httpContext, languageTag);
            var enrollmentContext = CreateSignInEnrollmentContext(
                openIdContext,
                connection,
                principal,
                bindingId,
                locale
            );
            var canEnroll = await enroller.CanEnrollAsync(enrollmentContext, cancellationToken);
            if (canEnroll)
                kinds.Add(enroller.Kind);
        }

        if (kinds.Count == 0)
        {
            var accessDenied = openIdContext.ErrorFactory.AccessDenied(
                SecondFactorUnavailableDescription
            );
            return await RefuseSignInAsync(
                httpContext,
                openIdContext,
                safeReturnUrl,
                languageTag,
                accessDenied,
                cancellationToken
            );
        }

        var properties = CreatePendingSignInProperties(
            kind: null,
            flowId: null,
            isDelivered: false,
            kinds,
            safeReturnUrl,
            languageTag,
            pending: null
        );
        properties.Items[EnrollmentBindingItem] = bindingId;
        await httpContext.SignInAsync(
            InteractiveAuthenticationDefaults.PendingSignInSchemeName,
            principal,
            properties
        );
        return RedirectToSurfacePage(
            httpContext,
            InteractiveAuthenticationDefaults.LoginEnrollPath,
            languageTag
        );
    }

    /// <summary>
    /// Serves the page where an end user whose password is verified chooses the kind to enroll during the sign-in. A
    /// request without a pending enrollment is redirected to the login page.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <returns>The page or a redirect.</returns>
    // See ADR-1566 decision 8.
    public async ValueTask<IResult> GetSignInEnrollPageAsync(HttpContext httpContext)
    {
        var pending = await httpContext.AuthenticateAsync(
            InteractiveAuthenticationDefaults.PendingSignInSchemeName
        );
        var bindingItem = pending.Properties is null
            ? null
            : ReadPendingItem(pending.Properties, EnrollmentBindingItem);
        if (!pending.Succeeded || pending.Properties is null || string.IsNullOrEmpty(bindingItem))
        {
            return RedirectToSurfacePage(
                httpContext,
                InteractiveAuthenticationDefaults.LoginPath,
                languageTag: null
            );
        }

        var enrollers = new List<IInteractiveSecondFactorEnroller>();
        foreach (var offeredKind in ReadOfferedKinds(pending.Properties))
        {
            if (SecondFactorEnrollers.TryGet(offeredKind, out var offeredEnroller))
                enrollers.Add(offeredEnroller);
        }

        if (enrollers.Count == 0)
        {
            return RedirectToSurfacePage(
                httpContext,
                InteractiveAuthenticationDefaults.LoginPath,
                languageTag: null
            );
        }

        var errorQueryValue = httpContext.Request.Query[ErrorQueryName].ToString();
        var tokens = IssueAntiforgeryTokens(httpContext);
        var branding = ReadBranding(httpContext);
        var security = InteractivePageSecurity.Create(branding);
        var frame = await CreatePageFrameAsync(
            httpContext,
            branding,
            security,
            httpContext.RequestAborted
        );
        var html = InteractiveHtmlResult.CreateBuffer();
        var form = new InteractivePageForm(tokens)
        {
            ErrorMessage = InteractiveSecurityEndpointHandler.DescribeError(
                errorQueryValue,
                frame.Locale.Messages
            ),
        };
        var options = new List<InteractiveSecondFactorOption>(enrollers.Count);
        foreach (var enroller in enrollers)
        {
            var option = new InteractiveSecondFactorOption
            {
                Kind = enroller.Kind,
                DisplayName = enroller.GetDisplayName(frame.Locale),
                RequiresScript = enroller.RequiresScript,
            };
            options.Add(option);
        }

        InteractiveAuthenticationPageRenderer.RenderSignInEnrollPage(html, frame, form, options);
        return new InteractiveHtmlResult(html, security.Policy);
    }

    /// <summary>
    /// Begins the enrollment of the kind the end user chooses, then redirects to the page that sets it up. A kind that
    /// the pending sign-in did not offer ends the pending sign-in, and a refusal redirects back to the chooser.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="kind">The kind the end user chooses, or <see langword="null"/>.</param>
    /// <returns>The redirect to the next page.</returns>
    // See ADR-1566 decision 8.
    public async ValueTask<IResult> PostSignInEnrollAsync(
        HttpContext httpContext,
        [FromForm(Name = InteractiveAuthenticationPageRenderer.KindFieldName)] string? kind
    )
    {
        var context = await ReadSignInEnrollmentAsync(
            httpContext,
            kind,
            httpContext.RequestAborted
        );
        if (!context.IsPending)
            return context.Refusal;

        var enroller = context.Enroller;
        var enrollmentContext = context.EnrollmentContext;
        var languageTag = context.LanguageTag;
        var begun = await enroller.BeginAsync(enrollmentContext, httpContext.RequestAborted);
        if (begun.IssuedCodes is { } issuedCodes)
            issuedCodes.Dispose();

        return begun.IsAccepted
            ? RedirectToSurfacePage(
                httpContext,
                InteractiveAuthenticationDefaults.LoginEnrollSetupPath,
                languageTag,
                (InteractiveAuthenticationPageRenderer.KindFieldName, enroller.Kind),
                (FlowQueryName, begun.EnrollmentId)
            )
            : RedirectToSurfacePage(
                httpContext,
                InteractiveAuthenticationDefaults.LoginEnrollPath,
                languageTag,
                (ErrorQueryName, begun.Error)
            );
    }

    /// <summary>
    /// Serves the page that sets a kind up during a sign-in, with its secret. A request without a pending enrollment is
    /// redirected to the login page, and an enrollment that has ended to the chooser with
    /// <c>?error=enrollment_ended</c>.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <returns>The page or a redirect.</returns>
    // See ADR-1566 decision 8.
    public async ValueTask<IResult> GetSignInEnrollSetupPageAsync(HttpContext httpContext)
    {
        var query = httpContext.Request.Query;
        var kind = query[InteractiveAuthenticationPageRenderer.KindFieldName].ToString();
        var flowId = query[FlowQueryName].ToString();
        var context = await ReadSignInEnrollmentAsync(
            httpContext,
            kind,
            httpContext.RequestAborted
        );
        if (!context.IsPending)
            return context.Refusal;

        var enroller = context.Enroller;
        var languageTag = context.LanguageTag;
        using var setup = await enroller.GetSetupOrDefaultAsync(
            context.EnrollmentContext,
            flowId,
            httpContext.RequestAborted
        );
        if (setup is null)
        {
            return RedirectToSurfacePage(
                httpContext,
                InteractiveAuthenticationDefaults.LoginEnrollPath,
                languageTag,
                (ErrorQueryName, InteractiveSecondFactorErrors.EnrollmentEnded)
            );
        }

        var errorQueryValue = query[ErrorQueryName].ToString();
        var tokens = IssueAntiforgeryTokens(httpContext);
        var branding = ReadBranding(httpContext);
        var security = InteractivePageSecurity.Create(branding);
        var frame = await CreatePageFrameAsync(
            httpContext,
            branding,
            security,
            httpContext.RequestAborted
        );
        var maxNameLength = enroller.MaxNameLength;
        var form = new InteractivePageForm(tokens)
        {
            ErrorMessage = InteractiveSecurityEndpointHandler.DescribeEnrollError(
                errorQueryValue,
                frame.Locale.Messages,
                maxNameLength
            ),
        };
        var kindName = enroller.GetDisplayName(frame.Locale);
        var view = new InteractiveSecurityEnrollView(
            enroller.Kind,
            kindName,
            flowId,
            maxNameLength,
            setup,
            InteractiveAuthenticationPageRenderer.LoginEnrollSetupFormAction
        );
        var html = InteractiveHtmlResult.CreateSensitiveBuffer();
        InteractiveAuthenticationPageRenderer.RenderSecurityEnrollPage(html, frame, form, view);
        return new InteractiveHtmlResult(html, security.Policy);
    }

    /// <summary>
    /// Confirms the kind the end user sets up during a sign-in with the code the page posts. A confirmed enrollment
    /// completes the second factor: the session is created and the end user continues to the return URL. An account
    /// that holds an authenticator by now is refused with <c>access_denied</c>, since a pending sign-in adds no factor
    /// to it. A wrong code or name redirects back to the setup page, and any other refusal to the chooser.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="kind">The kind of the pending enrollment, or <see langword="null"/>.</param>
    /// <param name="flow">The handle of the enrollment, or <see langword="null"/>.</param>
    /// <param name="code">The code that confirms the second factor, or <see langword="null"/>.</param>
    /// <param name="name">The name the end user gives the second factor, or <see langword="null"/> for the name of its
    /// kind.</param>
    /// <returns>The redirect to the next page or the response that refuses the sign-in.</returns>
    // See ADR-1566 decision 8.
    public async ValueTask<IResult> PostSignInEnrollSetupAsync(
        HttpContext httpContext,
        [FromForm(Name = InteractiveAuthenticationPageRenderer.KindFieldName)] string? kind,
        [FromForm(Name = InteractiveAuthenticationPageRenderer.FlowFieldName)] string? flow,
        [FromForm(Name = InteractiveAuthenticationPageRenderer.CodeFieldName)] string? code,
        [FromForm(Name = InteractiveAuthenticationPageRenderer.FactorNameFieldName)] string? name
    )
    {
        var context = await ReadSignInEnrollmentAsync(
            httpContext,
            kind,
            httpContext.RequestAborted
        );
        if (!context.IsPending)
            return context.Refusal;

        var enroller = context.Enroller;
        var enrollmentContext = context.EnrollmentContext;
        var languageTag = context.LanguageTag;
        var principal = enrollmentContext.Principal;
        var connection = enrollmentContext.Connection;
        var openIdContext = enrollmentContext.OpenIdContext;
        var identity = principal.Identities.FirstOrDefault(candidate => candidate.IsAuthenticated);
        var subjectId = openIdContext.GetSubjectId(principal);
        if (
            string.IsNullOrEmpty(flow)
            || identity is null
            || string.IsNullOrEmpty(subjectId)
            || !SecondFactorCatalog.TryGet(enroller.Kind, out var factor)
        )
        {
            await httpContext.SignOutAsync(
                InteractiveAuthenticationDefaults.PendingSignInSchemeName
            );
            return RedirectToSurfacePage(
                httpContext,
                InteractiveAuthenticationDefaults.LoginPath,
                languageTag
            );
        }

        // A pending sign-in adds no factor to an account that holds an authenticator by now.
        var held = await SecondFactorVerifier.GetHeldAsync(
            openIdContext,
            connection,
            principal,
            httpContext.RequestAborted
        );
        if (held.HoldsAuthenticator)
        {
            await httpContext.SignOutAsync(
                InteractiveAuthenticationDefaults.PendingSignInSchemeName
            );
            var accessDenied = openIdContext.ErrorFactory.AccessDenied(
                SecondFactorUnavailableDescription
            );
            return await RefuseSignInAsync(
                httpContext,
                openIdContext,
                context.ReturnUrl,
                languageTag,
                accessDenied,
                httpContext.RequestAborted
            );
        }

        string? error;
        if (string.IsNullOrEmpty(code))
        {
            error = InteractivePasswordChangeErrors.InvalidRequest;
        }
        else
        {
            var factorName = string.IsNullOrWhiteSpace(name)
                ? enroller.GetDisplayName(enrollmentContext.Locale)
                : name;
            var codeChars = code.AsSpan();
            using var codeSecret = Secret.Create(codeChars);
            var confirmed = await enroller.ConfirmAsync(
                enrollmentContext,
                flow,
                codeSecret,
                factorName,
                httpContext.RequestAborted
            );
            if (confirmed.IsAccepted)
            {
                return await CompleteSignInEnrollmentAsync(
                    httpContext,
                    enrollmentContext,
                    context.ReturnUrl,
                    languageTag,
                    factor,
                    identity,
                    subjectId,
                    httpContext.RequestAborted
                );
            }

            error = confirmed.Error;
        }

        var isRepeatable =
            error
            is InteractivePasswordChangeErrors.InvalidRequest
                or InteractiveSecondFactorErrors.InvalidCode
                or InteractiveSecondFactorErrors.InvalidName;
        return isRepeatable
            ? RedirectToSurfacePage(
                httpContext,
                InteractiveAuthenticationDefaults.LoginEnrollSetupPath,
                languageTag,
                (InteractiveAuthenticationPageRenderer.KindFieldName, enroller.Kind),
                (FlowQueryName, flow),
                (ErrorQueryName, error)
            )
            : RedirectToSurfacePage(
                httpContext,
                InteractiveAuthenticationDefaults.LoginEnrollPath,
                languageTag,
                (ErrorQueryName, error)
            );
    }

    /// <summary>
    /// Completes the sign-in of an end user whose enrollment is confirmed: records the factor, adds its authentication
    /// methods, validates the end user's standing again, creates the session and ends the pending sign-in.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="enrollmentContext">The context the enroller was called with.</param>
    /// <param name="returnUrl">The return URL the end user continues to.</param>
    /// <param name="languageTag">The language tag the pending sign-in carries, or <see langword="null"/>.</param>
    /// <param name="factor">The second factor the end user enrolled.</param>
    /// <param name="identity">The identity of the pending principal.</param>
    /// <param name="subjectId">The identifier of the subject.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The redirect to the return URL, or the refusal of the sign-in.</returns>
    // See ADR-1566 decision 8.
    private async ValueTask<IResult> CompleteSignInEnrollmentAsync(
        HttpContext httpContext,
        InteractiveSecondFactorEnrollmentContext enrollmentContext,
        string returnUrl,
        string? languageTag,
        IInteractiveSecondFactor factor,
        ClaimsIdentity identity,
        string subjectId,
        CancellationToken cancellationToken
    )
    {
        var principal = enrollmentContext.Principal;
        var openIdContext = enrollmentContext.OpenIdContext;
        await AuditEventRecorder.RecordSecondFactorVerifiedAsync(
            openIdContext,
            subjectId,
            localAccountId: null,
            factor.Kind
        );

        foreach (var method in factor.AuthenticationMethods)
        {
            AddAuthenticationMethod(identity, method);
        }

        await ApplySecondFactorAsync(
            identity,
            factor,
            enrollmentContext.Connection,
            cancellationToken
        );

        // The end user's standing is validated again, since it may have changed while the enrollment was under way.
        var standing = await ValidateStandingAsync(openIdContext, principal, cancellationToken);
        if (standing.HasError)
        {
            await httpContext.SignOutAsync(
                InteractiveAuthenticationDefaults.PendingSignInSchemeName
            );
            return await RefuseSignInAsync(
                httpContext,
                openIdContext,
                returnUrl,
                languageTag,
                standing.Error,
                cancellationToken
            );
        }

        var completed = await CompleteSignInAsync(
            httpContext,
            principal,
            returnUrl,
            hasFactor: true,
            cancellationToken
        );
        await httpContext.SignOutAsync(InteractiveAuthenticationDefaults.PendingSignInSchemeName);
        return completed;
    }

    /// <summary>
    /// Reads the pending enrollment of a request: the pending sign-in that holds an enrollment binding, the kind it
    /// offers and its connection. A request that holds none, or names a kind the sign-in did not offer, ends the
    /// pending sign-in and is redirected to the login page.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="kind">The kind the request names, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The pending enrollment, or the redirect that refuses the request.</returns>
    private async ValueTask<SignInEnrollment> ReadSignInEnrollmentAsync(
        HttpContext httpContext,
        string? kind,
        CancellationToken cancellationToken
    )
    {
        var pending = await httpContext.AuthenticateAsync(
            InteractiveAuthenticationDefaults.PendingSignInSchemeName
        );
        if (!pending.Succeeded || pending.Properties is null)
        {
            var noPendingRedirect = RedirectToSurfacePage(
                httpContext,
                InteractiveAuthenticationDefaults.LoginPath,
                languageTag: null
            );
            return new SignInEnrollment(noPendingRedirect);
        }

        var principal = pending.Principal;
        var properties = pending.Properties;
        var bindingId = ReadPendingItem(properties, EnrollmentBindingItem);
        var storedReturnUrl = ReadPendingItem(properties, ReturnUrlItem);
        var returnUrl = ResolveSafeReturnUrl(httpContext, storedReturnUrl);
        var storedUiLocales = ReadPendingItem(properties, UiLocalesItem);
        var languageTag = LocaleSelector.GetCarriedLanguageTag(storedUiLocales);
        if (string.IsNullOrEmpty(bindingId))
        {
            var noBindingRedirect = RedirectToSurfacePage(
                httpContext,
                InteractiveAuthenticationDefaults.LoginPath,
                languageTag: null
            );
            return new SignInEnrollment(noBindingRedirect);
        }

        var openIdContext = httpContext.GetOpenIdContext();
        var connection = await ResolveConnectionAsync(openIdContext, principal, cancellationToken);
        var offeredKinds = ReadOfferedKinds(properties);
        if (
            string.IsNullOrEmpty(kind)
            || !ContainsOrdinal(offeredKinds, kind)
            || !SecondFactorEnrollers.TryGet(kind, out var enroller)
            || connection is null
        )
        {
            await httpContext.SignOutAsync(
                InteractiveAuthenticationDefaults.PendingSignInSchemeName
            );
            var notOfferedRedirect = RedirectToSurfacePage(
                httpContext,
                InteractiveAuthenticationDefaults.LoginPath,
                languageTag
            );
            return new SignInEnrollment(notOfferedRedirect);
        }

        var locale = SelectLocale(httpContext, languageTag);
        var enrollmentContext = CreateSignInEnrollmentContext(
            openIdContext,
            connection,
            principal,
            bindingId,
            locale
        );
        return new SignInEnrollment(enroller, enrollmentContext, returnUrl, languageTag);
    }

    /// <summary>
    /// Creates the context an enroller is called with during a sign-in, which binds the enrollment to the pending
    /// sign-in.
    /// </summary>
    /// <param name="openIdContext">The context of the tenant and environment the request is for.</param>
    /// <param name="connection">The connection the end user signs in through.</param>
    /// <param name="principal">The principal whose password is verified.</param>
    /// <param name="bindingId">The binding identifier of the pending sign-in.</param>
    /// <param name="locale">The locale of the page.</param>
    /// <returns>The context.</returns>
    private static InteractiveSecondFactorEnrollmentContext CreateSignInEnrollmentContext(
        OpenIdContext openIdContext,
        ResolvedConnection connection,
        ClaimsPrincipal principal,
        string bindingId,
        InteractiveLocale locale
    ) =>
        new()
        {
            OpenIdContext = openIdContext,
            Connection = connection,
            Principal = principal,
            BindingId = bindingId,
            Locale = locale,
        };

    /// <summary>
    /// A pending enrollment of a sign-in, or the response that refuses the request that names none.
    /// </summary>
    private sealed class SignInEnrollment
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="SignInEnrollment"/> class.
        /// </summary>
        /// <param name="enroller">The enroller of the kind the request names.</param>
        /// <param name="enrollmentContext">The context the enroller is called with.</param>
        /// <param name="returnUrl">The return URL the end user continues to once the sign-in completes.</param>
        /// <param name="languageTag">The language tag the pending sign-in carries, or <see langword="null"/>.</param>
        public SignInEnrollment(
            IInteractiveSecondFactorEnroller enroller,
            InteractiveSecondFactorEnrollmentContext enrollmentContext,
            string returnUrl,
            string? languageTag
        )
        {
            Enroller = enroller;
            EnrollmentContext = enrollmentContext;
            ReturnUrl = returnUrl;
            LanguageTag = languageTag;
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="SignInEnrollment"/> class for a request that names no pending
        /// enrollment.
        /// </summary>
        /// <param name="refusal">The response that refuses the request.</param>
        public SignInEnrollment(IResult refusal)
        {
            Refusal = refusal;
            ReturnUrl = string.Empty;
        }

        /// <summary>
        /// Gets a value indicating whether the request names a pending enrollment.
        /// </summary>
        [MemberNotNullWhen(true, nameof(Enroller), nameof(EnrollmentContext))]
        [MemberNotNullWhen(false, nameof(Refusal))]
        public bool IsPending => Refusal is null;

        /// <summary>
        /// Gets the enroller of the kind the request names.
        /// </summary>
        public IInteractiveSecondFactorEnroller? Enroller { get; }

        /// <summary>
        /// Gets the context the enroller is called with.
        /// </summary>
        public InteractiveSecondFactorEnrollmentContext? EnrollmentContext { get; }

        /// <summary>
        /// Gets the return URL the end user continues to once the sign-in completes.
        /// </summary>
        public string ReturnUrl { get; }

        /// <summary>
        /// Gets the language tag the pending sign-in carries.
        /// </summary>
        public string? LanguageTag { get; }

        /// <summary>
        /// Gets the response that refuses the request, or <see langword="null"/> when the request names a pending
        /// enrollment.
        /// </summary>
        public IResult? Refusal { get; }
    }
}
