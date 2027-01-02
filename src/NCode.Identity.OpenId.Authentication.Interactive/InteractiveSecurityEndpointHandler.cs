// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using NCode.Buffers;
using NCode.Identity.AspNetCore;
using NCode.Identity.OpenId.Authentication.Sessions;
using NCode.Identity.OpenId.Authentication.Subject;
using NCode.Identity.OpenId.Connections;
using NCode.Identity.OpenId.Contexts;
using NCode.Identity.OpenId.Tenants;
using NCode.Identity.Registration.AspNetCore;
using NCode.Jose;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// Maps the security pages of the interactive surface, where the signed-in end user lists, enrolls and removes their
/// second factors. Every change needs a proof of the end user no older than 5 minutes: a verified password and, for an
/// account that holds an authenticator, a completed second factor, which the confirmation page asks for. The pages are
/// not found for an end user whose account can't hold a second factor, as with a backend that stores none; an account
/// that can hold one but holds none sees them.
/// </summary>
// See ADR-1566 and ADR-1567.
internal sealed class InteractiveSecurityEndpointHandler(
    IInteractiveSecondFactorCatalog secondFactorCatalog,
    InteractiveSecondFactorEnrollers secondFactorEnrollers,
    IInteractiveSecondFactorManager secondFactorManager,
    InteractiveSecondFactorVerifier secondFactorVerifier,
    IInteractivePasswordConfirmer passwordConfirmer,
    IInteractiveSessionProofs sessionProofs,
    InteractiveSessionProofRecorder sessionProofRecorder,
    IPostCommitSecurityEffects postCommitSecurityEffects,
    IConnectionResolver connectionResolver,
    ISessionService sessionService,
    IAntiforgery antiforgery,
    SinglePageBundle<InteractiveBundleShell> bundle,
    InteractiveSurfacePaths surfacePaths,
    ITenantEnvironmentCatalog tenantEnvironmentCatalog,
    InteractiveLocaleSelector localeSelector
)
    : BaseInteractiveEndpointHandler(
        connectionResolver,
        sessionService,
        antiforgery,
        bundle,
        surfacePaths,
        tenantEnvironmentCatalog,
        localeSelector
    ),
        IEndpointProvider
{
    /// <summary>
    /// The <c>error</c> query value of a password the confirmation page refused.
    /// </summary>
    internal const string InvalidPasswordCode = "invalid_password";

    /// <summary>
    /// The <c>status</c> query value of the security page after a second factor is added.
    /// </summary>
    internal const string EnrolledStatus = "enrolled";

    /// <summary>
    /// The <c>status</c> query value of the security page after a second factor is removed.
    /// </summary>
    internal const string RemovedStatus = "removed";

    /// <summary>
    /// The <c>status</c> query value of the security page after a second factor is renamed.
    /// </summary>
    internal const string RenamedStatus = "renamed";

    /// <summary>
    /// The name of the query value and the form field that carry the kind of a second factor.
    /// </summary>
    private const string KindQueryName = InteractiveAuthenticationPageRenderer.KindFieldName;

    /// <summary>
    /// Gets the catalog of the registered kinds of second factor.
    /// </summary>
    private IInteractiveSecondFactorCatalog SecondFactorCatalog { get; } = secondFactorCatalog;

    /// <summary>
    /// Gets the registered enrollers by the kind each one enrolls.
    /// </summary>
    private InteractiveSecondFactorEnrollers SecondFactorEnrollers { get; } = secondFactorEnrollers;

    /// <summary>
    /// Gets the manager that lists and removes the second factors of an account.
    /// </summary>
    private IInteractiveSecondFactorManager SecondFactorManager { get; } = secondFactorManager;

    /// <summary>
    /// Gets the verifier that reads an account's second factors and judges a response to one.
    /// </summary>
    private InteractiveSecondFactorVerifier SecondFactorVerifier { get; } = secondFactorVerifier;

    /// <summary>
    /// Gets the confirmer of the signed-in end user's password.
    /// </summary>
    private IInteractivePasswordConfirmer PasswordConfirmer { get; } = passwordConfirmer;

    /// <summary>
    /// Gets the recent proofs of the sessions' end users.
    /// </summary>
    private IInteractiveSessionProofs SessionProofs { get; } = sessionProofs;

    /// <summary>
    /// Gets the recorder that starts the recent proof of a session's end user and notes a completed second factor in
    /// it.
    /// </summary>
    private InteractiveSessionProofRecorder SessionProofRecorder { get; } = sessionProofRecorder;

    /// <summary>
    /// Gets the security effects that follow a committed change.
    /// </summary>
    private IPostCommitSecurityEffects PostCommitSecurityEffects { get; } =
        postCommitSecurityEffects;

    /// <inheritdoc />
    public void Map(IEndpointRouteBuilder endpoints)
    {
        // The pages call the surface from its own origin, so no CORS policy applies to it, and the enrollment page
        // shows a secret, so no response is stored.
        var surface = endpoints.MapGroup(string.Empty).WithFrontChannel().WithNoStore();

        surface.MapGet(InteractiveAuthenticationDefaults.SecurityPath, GetSecurityPageAsync);
        surface.MapGet(InteractiveAuthenticationDefaults.SecurityConfirmPath, GetConfirmPageAsync);
        surface.MapPost(InteractiveAuthenticationDefaults.SecurityConfirmPath, PostConfirmAsync);
        surface.MapPost(
            InteractiveAuthenticationDefaults.SecurityEnrollBeginPath,
            PostBeginEnrollmentAsync
        );
        surface.MapGet(InteractiveAuthenticationDefaults.SecurityEnrollPath, GetEnrollPageAsync);
        surface.MapPost(
            InteractiveAuthenticationDefaults.SecurityEnrollPath,
            PostConfirmEnrollmentAsync
        );
        surface.MapPost(InteractiveAuthenticationDefaults.SecurityRemovePath, PostRemoveAsync);
        surface.MapPost(InteractiveAuthenticationDefaults.SecurityRenamePath, PostRenameAsync);
    }

    /// <summary>
    /// Maps the error code the security page or the confirmation page receives to the page's message for it.
    /// </summary>
    /// <param name="error">The error code, or <see langword="null"/>.</param>
    /// <param name="messages">The messages in the language of the page.</param>
    /// <returns>The message, or <see langword="null"/> when there is no error.</returns>
    internal static string? DescribeError(string? error, InteractiveMessages messages) =>
        error switch
        {
            null or "" => null,
            InvalidPasswordCode => messages.InvalidPasswordError,
            InteractivePasswordChangeErrors.InvalidRequest => messages.MissingFieldsError,
            InteractiveSecondFactorErrors.InvalidCode => messages.InvalidCodeError,
            InteractiveSecondFactorErrors.EnrollmentEnded => messages.EnrollmentEndedError,
            InteractiveSecondFactorErrors.TooManyCredentials => messages.TooManyFactorsError,
            InteractiveSecondFactorErrors.TooManyAttempts => messages.ConfirmTooManyAttemptsError,
            InteractiveSecondFactorErrors.InvalidName => string.Format(
                CultureInfo.InvariantCulture,
                messages.InvalidNameErrorFormat,
                InteractiveSecondFactorCredential.MaxNameLength
            ),
            InteractiveSecondFactorErrors.InvalidPasskey
            or InteractiveSecondFactorErrors.SignatureCounterNotAdvanced =>
                messages.InvalidPasskeyError,
            _ => messages.SecondFactorUnavailableError,
        };

    /// <summary>
    /// Maps the error code the enrollment page receives to the page's message for it, which names the limit of the
    /// field when the name is refused.
    /// </summary>
    /// <param name="error">The error code, or <see langword="null"/>.</param>
    /// <param name="messages">The messages in the language of the page.</param>
    /// <param name="maxNameLength">The number of characters the name of the second factor has at most.</param>
    /// <returns>The message, or <see langword="null"/> when there is no error.</returns>
    internal static string? DescribeEnrollError(
        string? error,
        InteractiveMessages messages,
        int maxNameLength
    ) =>
        error == InteractiveSecondFactorErrors.InvalidName
            ? string.Format(
                CultureInfo.InvariantCulture,
                messages.InvalidNameErrorFormat,
                maxNameLength
            )
            : DescribeError(error, messages);

    /// <summary>
    /// Serves the security page with the end user's second factors and the kinds they can add. A request without an
    /// active session is redirected to the login page.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <returns>The page, or the response that refuses the request.</returns>
    public async ValueTask<IResult> GetSecurityPageAsync(HttpContext httpContext)
    {
        var access = await ReadSessionAsync(httpContext, httpContext.RequestAborted);
        if (!access.IsGranted)
            return access.Refusal;

        var session = access.Session;
        var credentials = await SecondFactorManager.ListOrDefaultAsync(
            session.OpenIdContext,
            session.Principal,
            httpContext.RequestAborted
        );
        if (credentials is null)
            return TypedResults.NotFound();

        var query = httpContext.Request.Query;
        var errorQueryValue = query[ErrorQueryName].ToString();
        var statusQueryValue = query[StatusQueryName].ToString();
        var tokens = IssueAntiforgeryTokens(httpContext);
        var branding = ReadBranding(httpContext);
        var security = InteractivePageSecurity.Create(branding);
        var frame = await CreatePageFrameAsync(
            httpContext,
            branding,
            security,
            httpContext.RequestAborted
        );
        var locale = frame.Locale;
        var messages = locale.Messages;
        var form = new InteractivePageForm(tokens)
        {
            ErrorMessage = DescribeError(errorQueryValue, messages),
            StatusMessage = statusQueryValue switch
            {
                EnrolledStatus => messages.SecurityEnrolledStatus,
                RemovedStatus => messages.SecurityRemovedStatus,
                RenamedStatus => messages.SecurityRenamedStatus,
                _ => null,
            },
        };
        var factors = new List<InteractiveSecurityFactor>(credentials.Count);
        foreach (var credential in credentials)
        {
            var kindName = GetKindName(credential.Kind, locale);
            var factor = new InteractiveSecurityFactor(credential, kindName);
            factors.Add(factor);
        }

        var enrollmentContext = CreateEnrollmentContext(session, locale);
        var kinds = new List<InteractiveSecondFactorOption>();
        foreach (var enroller in SecondFactorEnrollers.All)
        {
            var canEnroll = await enroller.CanEnrollAsync(
                enrollmentContext,
                httpContext.RequestAborted
            );
            if (!canEnroll)
                continue;

            var option = new InteractiveSecondFactorOption
            {
                Kind = enroller.Kind,
                DisplayName = enroller.GetDisplayName(locale),
                RequiresScript = enroller.RequiresScript,
            };
            kinds.Add(option);
        }

        var holdsOtherFactor = false;
        var holdsRecoveryCodes = false;
        foreach (var credential in credentials)
        {
            if (credential.Kind == SecondFactorKinds.RecoveryCode)
                holdsRecoveryCodes = true;
            else
                holdsOtherFactor = true;
        }

        var offersRecoveryCodes = kinds.Exists(option =>
            option.Kind == SecondFactorKinds.RecoveryCode
        );
        var view = new InteractiveSecurityView
        {
            Factors = factors,
            Kinds = kinds,
            IsMissingRecoveryCodes = holdsOtherFactor && !holdsRecoveryCodes && offersRecoveryCodes,
        };
        var html = InteractiveHtmlResult.CreateBuffer();
        InteractiveAuthenticationPageRenderer.RenderSecurityPage(html, frame, form, view);
        return new InteractiveHtmlResult(html, security.Policy);
    }

    /// <summary>
    /// Serves the page that confirms the end user. It asks for the password while the session has no recent proof, then
    /// for a second factor when the account holds an authenticator, and redirects to the return URL once the proof is
    /// complete. An account whose authenticators can't be completed is sent back to the security page with an error.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <returns>The page, a redirect, or the response that refuses the request.</returns>
    public async ValueTask<IResult> GetConfirmPageAsync(HttpContext httpContext)
    {
        var access = await AuthorizeAsync(httpContext, httpContext.RequestAborted);
        if (!access.IsGranted)
            return access.Refusal;

        var session = access.Session;
        var query = httpContext.Request.Query;
        var languageTag = LocaleSelector.GetCarriedLanguageTag(
            query[InteractiveAuthenticationPageRenderer.UiLocalesFieldName]
        );
        var requestedReturnUrl = query[ReturnUrlName].ToString();
        var returnUrl = ResolveReturnUrl(httpContext, requestedReturnUrl);
        var status = await ReadProofStatusAsync(session, httpContext.RequestAborted);
        if (status.IsComplete)
            return RedirectToReturnUrl(returnUrl, languageTag);

        var proof = status.Proof;
        if (proof is not null && status.Completable.Count == 0)
            return RedirectToUnavailable(httpContext, languageTag);

        IInteractiveSecondFactor? pendingFactor = null;
        var otherFactors = new List<IInteractiveSecondFactor>();
        foreach (var factor in status.Completable)
        {
            if (string.Equals(factor.Kind, proof?.PendingKind, StringComparison.Ordinal))
                pendingFactor = factor;
            else
                otherFactors.Add(factor);
        }

        string? scriptOptions = null;
        if (pendingFactor is { RequiresScript: true })
        {
            if (proof?.PendingFlowId is { } pendingFlowId)
            {
                scriptOptions = await pendingFactor.GetScriptOptionsOrDefaultAsync(
                    session.OpenIdContext,
                    session.Connection,
                    session.Principal,
                    pendingFlowId,
                    httpContext.RequestAborted
                );
            }

            if (scriptOptions is null)
            {
                otherFactors.Add(pendingFactor);
                pendingFactor = null;
            }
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
        var locale = frame.Locale;
        var form = new InteractivePageForm(tokens)
        {
            ReturnUrl = returnUrl,
            ErrorMessage = DescribeError(errorQueryValue, locale.Messages),
        };
        var kinds = new List<InteractiveSecondFactorOption>(otherFactors.Count);
        foreach (var factor in otherFactors)
        {
            var option = new InteractiveSecondFactorOption
            {
                Kind = factor.Kind,
                DisplayName = factor.GetDisplayName(locale),
                RequiresScript = factor.RequiresScript,
            };
            kinds.Add(option);
        }

        var view = new InteractiveSecurityConfirmView
        {
            AsksForPassword = proof is null,
            AsksForCode = pendingFactor is not null,
            Kinds = kinds,
            ScriptOptions = scriptOptions,
        };
        var html = InteractiveHtmlResult.CreateBuffer();
        InteractiveAuthenticationPageRenderer.RenderSecurityConfirmPage(html, frame, form, view);
        return new InteractiveHtmlResult(html, security.Policy);
    }

    /// <summary>
    /// Confirms the end user from what the confirmation page posts: the password, which starts a proof; the kind of a
    /// second factor, which asks for it; or the code of the second factor the end user was asked for, which completes
    /// the proof. Then it redirects to the confirmation page, with <c>?error=</c> when what was posted is refused, and
    /// that page redirects on to the return URL once the proof is complete. A request without an active session is
    /// redirected to the login page.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="password">The password the end user presents, or <see langword="null"/>.</param>
    /// <param name="kind">The kind of the second factor the end user chose, or <see langword="null"/>.</param>
    /// <param name="code">The code of the second factor the end user was asked for, or <see langword="null"/>.</param>
    /// <param name="requestedReturnUrl">The address to return to once the end user is confirmed, or
    /// <see langword="null"/>.</param>
    /// <param name="uiLocales">The language tag the form carried, or <see langword="null"/>.</param>
    /// <returns>The redirect to the confirmation page, or the response that refuses the request.</returns>
    public async ValueTask<IResult> PostConfirmAsync(
        HttpContext httpContext,
        [FromForm(Name = InteractiveAuthenticationPageRenderer.PasswordFieldName)] string? password,
        [FromForm(Name = InteractiveAuthenticationPageRenderer.KindFieldName)] string? kind,
        [FromForm(Name = InteractiveAuthenticationPageRenderer.CodeFieldName)] string? code,
        [FromForm(Name = InteractiveAuthenticationPageRenderer.ReturnUrlFieldName)]
            string? requestedReturnUrl,
        [FromForm(Name = InteractiveAuthenticationPageRenderer.UiLocalesFieldName)]
            string? uiLocales
    )
    {
        var access = await AuthorizeAsync(httpContext, httpContext.RequestAborted);
        if (!access.IsGranted)
            return access.Refusal;

        var session = access.Session;
        var languageTag = LocaleSelector.GetCarriedLanguageTag(uiLocales);
        var returnUrl = ResolveReturnUrl(httpContext, requestedReturnUrl);
        string? error;
        if (!string.IsNullOrEmpty(password))
        {
            error = await ConfirmPasswordAsync(
                httpContext,
                session,
                password,
                languageTag,
                httpContext.RequestAborted
            );
        }
        else if (!string.IsNullOrEmpty(code))
        {
            error = await ConfirmCodeAsync(session, code, httpContext.RequestAborted);
        }
        else if (!string.IsNullOrEmpty(kind))
        {
            error = await ChooseFactorAsync(
                httpContext,
                session,
                kind,
                languageTag,
                httpContext.RequestAborted
            );
        }
        else
        {
            error = InteractivePasswordChangeErrors.InvalidRequest;
        }

        // The page itself redirects to the return URL once the proof is complete.
        return RedirectToConfirm(httpContext, returnUrl, languageTag, error);
    }

    /// <summary>
    /// Begins the enrollment of a second factor, then redirects to the page that sets it up, or back to the security
    /// page with <c>?error=</c> and the reason the enrollment is refused. Without a recent proof of the end user it
    /// redirects to the confirmation page.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="kind">The kind of the second factor to add, or <see langword="null"/>.</param>
    /// <param name="uiLocales">The language tag the form carried, or <see langword="null"/>.</param>
    /// <returns>The redirect to the next page, or the response that refuses the request.</returns>
    public async ValueTask<IResult> PostBeginEnrollmentAsync(
        HttpContext httpContext,
        [FromForm(Name = InteractiveAuthenticationPageRenderer.KindFieldName)] string? kind,
        [FromForm(Name = InteractiveAuthenticationPageRenderer.UiLocalesFieldName)]
            string? uiLocales
    )
    {
        var access = await AuthorizeAsync(httpContext, httpContext.RequestAborted);
        if (!access.IsGranted)
            return access.Refusal;

        var session = access.Session;
        var languageTag = LocaleSelector.GetCarriedLanguageTag(uiLocales);
        if (string.IsNullOrEmpty(kind) || !SecondFactorEnrollers.TryGet(kind, out var enroller))
        {
            return RedirectToUnavailable(httpContext, languageTag);
        }

        var securityUrl = ResolveReturnUrl(httpContext, requestedReturnUrl: null);
        var confirm = await GetConfirmRedirectOrDefaultAsync(
            httpContext,
            session,
            securityUrl,
            languageTag,
            httpContext.RequestAborted
        );
        if (confirm is not null)
            return confirm;

        var locale = SelectLocale(httpContext, languageTag);
        var enrollmentContext = CreateEnrollmentContext(session, locale);
        var begun = await enroller.BeginAsync(enrollmentContext, httpContext.RequestAborted);
        if (begun.IssuedCodes is { } issuedCodes)
        {
            using (issuedCodes)
            {
                var codesBranding = ReadBranding(httpContext);
                var codesSecurity = InteractivePageSecurity.Create(codesBranding);
                var codesFrame = await CreatePageFrameAsync(
                    httpContext,
                    codesBranding,
                    codesSecurity,
                    httpContext.RequestAborted
                );
                var kindName = enroller.GetDisplayName(codesFrame.Locale);
                var codesHtml = InteractiveHtmlResult.CreateSensitiveBuffer();
                InteractiveAuthenticationPageRenderer.RenderRecoveryCodesPage(
                    codesHtml,
                    codesFrame,
                    kindName,
                    issuedCodes
                );
                return new InteractiveHtmlResult(codesHtml, codesSecurity.Policy);
            }
        }

        return begun.IsAccepted
            ? RedirectToSurfacePage(
                httpContext,
                InteractiveAuthenticationDefaults.SecurityEnrollPath,
                languageTag,
                (KindQueryName, kind),
                (FlowQueryName, begun.EnrollmentId)
            )
            : RedirectToSurfacePage(
                httpContext,
                InteractiveAuthenticationDefaults.SecurityPath,
                languageTag,
                (ErrorQueryName, begun.Error)
            );
    }

    /// <summary>
    /// Serves the page that sets a pending second factor up, with its secret. Without a recent proof of the end user it
    /// redirects to the confirmation page, which returns to it, and it redirects to the security page with
    /// <c>?error=</c> once the enrollment has ended.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <returns>The page, a redirect, or the response that refuses the request.</returns>
    public async ValueTask<IResult> GetEnrollPageAsync(HttpContext httpContext)
    {
        var access = await AuthorizeAsync(httpContext, httpContext.RequestAborted);
        if (!access.IsGranted)
            return access.Refusal;

        var session = access.Session;
        var query = httpContext.Request.Query;
        var languageTag = LocaleSelector.GetCarriedLanguageTag(
            query[InteractiveAuthenticationPageRenderer.UiLocalesFieldName]
        );
        var kind = query[KindQueryName].ToString();
        var flowId = query[FlowQueryName].ToString();
        if (!SecondFactorEnrollers.TryGet(kind, out var enroller))
            return RedirectToUnavailable(httpContext, languageTag);

        var enrollUrl = BuildEnrollUrl(httpContext, kind, flowId);
        var confirm = await GetConfirmRedirectOrDefaultAsync(
            httpContext,
            session,
            enrollUrl,
            languageTag,
            httpContext.RequestAborted
        );
        if (confirm is not null)
            return confirm;

        var locale = SelectLocale(httpContext, languageTag);
        var enrollmentContext = CreateEnrollmentContext(session, locale);
        using var setup = await enroller.GetSetupOrDefaultAsync(
            enrollmentContext,
            flowId,
            httpContext.RequestAborted
        );
        if (setup is null)
        {
            return RedirectToSurfacePage(
                httpContext,
                InteractiveAuthenticationDefaults.SecurityPath,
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
            ErrorMessage = DescribeEnrollError(
                errorQueryValue,
                frame.Locale.Messages,
                maxNameLength
            ),
        };
        var kindName = enroller.GetDisplayName(frame.Locale);
        var view = new InteractiveSecurityEnrollView(kind, kindName, flowId, maxNameLength, setup);
        var html = InteractiveHtmlResult.CreateSensitiveBuffer();
        InteractiveAuthenticationPageRenderer.RenderSecurityEnrollPage(html, frame, form, view);
        return new InteractiveHtmlResult(html, security.Policy);
    }

    /// <summary>
    /// Confirms a pending second factor with the code the enrollment page posts, which makes it active and counts as
    /// completing it in the end user's recent proof, then redirects to the security page with <c>?status=enrolled</c>.
    /// A wrong code or name redirects back to the enrollment page with <c>?error=</c>, and an enrollment that has ended
    /// to the security page. Without a recent proof of the end user it redirects to the confirmation page, which
    /// returns to the enrollment page.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="kind">The kind of the pending second factor, or <see langword="null"/>.</param>
    /// <param name="flow">The handle of the enrollment, or <see langword="null"/>.</param>
    /// <param name="code">The code that confirms the second factor, or <see langword="null"/>.</param>
    /// <param name="name">The name the end user gives the second factor, or <see langword="null"/> for the name of its
    /// kind.</param>
    /// <param name="uiLocales">The language tag the form carried, or <see langword="null"/>.</param>
    /// <returns>The redirect to the next page, or the response that refuses the request.</returns>
    public async ValueTask<IResult> PostConfirmEnrollmentAsync(
        HttpContext httpContext,
        [FromForm(Name = InteractiveAuthenticationPageRenderer.KindFieldName)] string? kind,
        [FromForm(Name = InteractiveAuthenticationPageRenderer.FlowFieldName)] string? flow,
        [FromForm(Name = InteractiveAuthenticationPageRenderer.CodeFieldName)] string? code,
        [FromForm(Name = InteractiveAuthenticationPageRenderer.FactorNameFieldName)] string? name,
        [FromForm(Name = InteractiveAuthenticationPageRenderer.UiLocalesFieldName)]
            string? uiLocales
    )
    {
        var access = await AuthorizeAsync(httpContext, httpContext.RequestAborted);
        if (!access.IsGranted)
            return access.Refusal;

        var session = access.Session;
        var languageTag = LocaleSelector.GetCarriedLanguageTag(uiLocales);
        if (
            string.IsNullOrEmpty(kind)
            || string.IsNullOrEmpty(flow)
            || !SecondFactorEnrollers.TryGet(kind, out var enroller)
        )
        {
            return RedirectToUnavailable(httpContext, languageTag);
        }

        var enrollUrl = BuildEnrollUrl(httpContext, kind, flow);
        var confirm = await GetConfirmRedirectOrDefaultAsync(
            httpContext,
            session,
            enrollUrl,
            languageTag,
            httpContext.RequestAborted
        );
        if (confirm is not null)
            return confirm;

        string? error;
        if (string.IsNullOrEmpty(code))
        {
            error = InteractivePasswordChangeErrors.InvalidRequest;
        }
        else
        {
            var locale = SelectLocale(httpContext, languageTag);
            var factorName = string.IsNullOrWhiteSpace(name)
                ? enroller.GetDisplayName(locale)
                : name;
            var enrollmentContext = CreateEnrollmentContext(session, locale);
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
                await SessionProofRecorder.RecordFactorAsync(
                    session.OpenIdContext,
                    session.Principal,
                    session.SessionId
                );
                return RedirectToSurfacePage(
                    httpContext,
                    InteractiveAuthenticationDefaults.SecurityPath,
                    languageTag,
                    (StatusQueryName, EnrolledStatus)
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
                InteractiveAuthenticationDefaults.SecurityEnrollPath,
                languageTag,
                (KindQueryName, kind),
                (FlowQueryName, flow),
                (ErrorQueryName, error)
            )
            : RedirectToSurfacePage(
                httpContext,
                InteractiveAuthenticationDefaults.SecurityPath,
                languageTag,
                (ErrorQueryName, error)
            );
    }

    /// <summary>
    /// Removes one of the end user's second factors and ends their other sessions, then redirects to the security page
    /// with <c>?status=removed</c>. A second factor the end user doesn't hold, such as one another request removed
    /// first, redirects to the page without a message. Without a recent proof of the end user it redirects to the
    /// confirmation page.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="credentialId">The identifier of the second factor to remove, or <see langword="null"/>.</param>
    /// <param name="uiLocales">The language tag the form carried, or <see langword="null"/>.</param>
    /// <returns>The redirect to the next page, or the response that refuses the request.</returns>
    public async ValueTask<IResult> PostRemoveAsync(
        HttpContext httpContext,
        [FromForm(Name = InteractiveAuthenticationPageRenderer.CredentialIdFieldName)]
            string? credentialId,
        [FromForm(Name = InteractiveAuthenticationPageRenderer.UiLocalesFieldName)]
            string? uiLocales
    )
    {
        var access = await AuthorizeAsync(httpContext, httpContext.RequestAborted);
        if (!access.IsGranted)
            return access.Refusal;

        var session = access.Session;
        var languageTag = LocaleSelector.GetCarriedLanguageTag(uiLocales);
        var securityUrl = ResolveReturnUrl(httpContext, requestedReturnUrl: null);
        var confirm = await GetConfirmRedirectOrDefaultAsync(
            httpContext,
            session,
            securityUrl,
            languageTag,
            httpContext.RequestAborted
        );
        if (confirm is not null)
            return confirm;

        var locale = SelectLocale(httpContext, languageTag);
        var isRemoved = false;
        if (!string.IsNullOrEmpty(credentialId))
        {
            isRemoved = await SecondFactorManager.RemoveAsync(
                session.OpenIdContext,
                session.Principal,
                credentialId,
                locale,
                httpContext.RequestAborted
            );
        }

        if (isRemoved)
        {
            // The removal keeps the current session and ends every other one. The second factor is gone, so the
            // termination runs on its own bounded token and a failure is logged. See ADR-1566 and ADR-1351.
            await PostCommitSecurityEffects.TerminateOtherSessionsAsync(
                session.OpenIdContext,
                session.SubjectId,
                session.SessionId,
                SessionTerminationReasons.SecondFactorRemoved
            );
        }

        return RedirectToSurfacePage(
            httpContext,
            InteractiveAuthenticationDefaults.SecurityPath,
            languageTag,
            (StatusQueryName, isRemoved ? RemovedStatus : null)
        );
    }

    /// <summary>
    /// Renames one of the end user's second factors, then redirects to the security page with
    /// <c>?status=renamed</c>. A name that is empty or too long redirects with <c>?error=invalid_name</c>. A second
    /// factor the end user doesn't hold redirects to the page without a message. No session ends. Without a recent
    /// proof of the end user it redirects to the confirmation page.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="credentialId">The identifier of the second factor to rename, or <see langword="null"/>.</param>
    /// <param name="name">The new name, or <see langword="null"/>.</param>
    /// <param name="uiLocales">The language tag the form carried, or <see langword="null"/>.</param>
    /// <returns>The redirect to the next page, or the response that refuses the request.</returns>
    public async ValueTask<IResult> PostRenameAsync(
        HttpContext httpContext,
        [FromForm(Name = InteractiveAuthenticationPageRenderer.CredentialIdFieldName)]
            string? credentialId,
        [FromForm(Name = InteractiveAuthenticationPageRenderer.FactorNameFieldName)] string? name,
        [FromForm(Name = InteractiveAuthenticationPageRenderer.UiLocalesFieldName)]
            string? uiLocales
    )
    {
        var access = await AuthorizeAsync(httpContext, httpContext.RequestAborted);
        if (!access.IsGranted)
            return access.Refusal;

        var session = access.Session;
        var languageTag = LocaleSelector.GetCarriedLanguageTag(uiLocales);
        var securityUrl = ResolveReturnUrl(httpContext, requestedReturnUrl: null);
        var confirm = await GetConfirmRedirectOrDefaultAsync(
            httpContext,
            session,
            securityUrl,
            languageTag,
            httpContext.RequestAborted
        );
        if (confirm is not null)
            return confirm;

        var trimmedName = name?.Trim();
        if (
            string.IsNullOrEmpty(trimmedName)
            || trimmedName.Length > InteractiveSecondFactorCredential.MaxNameLength
        )
        {
            return RedirectToSurfacePage(
                httpContext,
                InteractiveAuthenticationDefaults.SecurityPath,
                languageTag,
                (ErrorQueryName, InteractiveSecondFactorErrors.InvalidName)
            );
        }

        var isRenamed = false;
        if (!string.IsNullOrEmpty(credentialId))
        {
            isRenamed = await SecondFactorManager.RenameAsync(
                session.OpenIdContext,
                session.Principal,
                credentialId,
                trimmedName,
                httpContext.RequestAborted
            );
        }

        return RedirectToSurfacePage(
            httpContext,
            InteractiveAuthenticationDefaults.SecurityPath,
            languageTag,
            (StatusQueryName, isRenamed ? RenamedStatus : null)
        );
    }

    /// <summary>
    /// Confirms the end user's password, which starts a proof. When the account holds authenticators of one kind it
    /// then asks for that kind, since there is no choice to offer.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="session">The session of the end user.</param>
    /// <param name="password">The password the end user presents.</param>
    /// <param name="languageTag">The language tag the form carried, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The error code of a refused password, or <see langword="null"/>.</returns>
    private async ValueTask<string?> ConfirmPasswordAsync(
        HttpContext httpContext,
        InteractiveSecuritySession session,
        string password,
        string? languageTag,
        CancellationToken cancellationToken
    )
    {
        var passwordChars = password.AsSpan();
        using var passwordSecret = Secret.Create(passwordChars);
        var isConfirmed = await PasswordConfirmer.ConfirmPasswordAsync(
            session.OpenIdContext,
            session.Principal,
            passwordSecret,
            cancellationToken
        );
        if (!isConfirmed)
            return InvalidPasswordCode;

        // The password is verified and audited by then, so the proof is recorded as a sign-in's is.
        await SessionProofRecorder.RecordStartAsync(
            session.OpenIdContext,
            session.Principal,
            session.SessionId,
            hasFactor: false
        );

        // A proof that couldn't be recorded reads as none, so no second factor is asked for and the page asks for the
        // password again.
        var status = await ReadProofStatusAsync(session, cancellationToken);
        return status.Completable.Count == 1
            ? await BeginFactorAsync(
                httpContext,
                session,
                status.Completable[0],
                languageTag,
                cancellationToken
            )
            : null;
    }

    /// <summary>
    /// Asks for the second factor of the kind the end user chose. Without a proof, or with a complete one, it does
    /// nothing: the page asks for the password or redirects on.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="session">The session of the end user.</param>
    /// <param name="kind">The kind of the second factor.</param>
    /// <param name="languageTag">The language tag the form carried, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The error code of a second factor the end user can't be asked for, or <see langword="null"/>.</returns>
    private async ValueTask<string?> ChooseFactorAsync(
        HttpContext httpContext,
        InteractiveSecuritySession session,
        string kind,
        string? languageTag,
        CancellationToken cancellationToken
    )
    {
        var status = await ReadProofStatusAsync(session, cancellationToken);
        if (status.Proof is null || status.IsComplete)
            return null;

        var factor = status.Completable.FirstOrDefault(candidate =>
            string.Equals(candidate.Kind, kind, StringComparison.Ordinal)
        );
        return factor is null
            ? InteractiveSecondFactorErrors.Unavailable
            : await BeginFactorAsync(httpContext, session, factor, languageTag, cancellationToken);
    }

    /// <summary>
    /// Asks for a second factor and notes its challenge in the end user's recent proof.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="session">The session of the end user.</param>
    /// <param name="factor">The second factor, which the end user can complete.</param>
    /// <param name="languageTag">The language tag the form carried, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The error code of a second factor that refuses to begin, or <see langword="null"/>.</returns>
    private async ValueTask<string?> BeginFactorAsync(
        HttpContext httpContext,
        InteractiveSecuritySession session,
        IInteractiveSecondFactor factor,
        string? languageTag,
        CancellationToken cancellationToken
    )
    {
        var locale = SelectLocale(httpContext, languageTag);
        var begun = await factor.BeginAsync(
            session.OpenIdContext,
            session.Connection,
            session.Principal,
            locale,
            cancellationToken
        );
        if (!begun.IsAccepted)
            return begun.Error;

        await SessionProofs.UpdateAsync(
            session.OpenIdContext,
            session.SessionId,
            current => current with { PendingKind = factor.Kind, PendingFlowId = begun.FlowId },
            cancellationToken
        );
        return null;
    }

    /// <summary>
    /// Judges the code of the second factor the end user was asked for, which completes their recent proof. Without a
    /// pending second factor it does nothing, and the page asks for what the proof lacks.
    /// </summary>
    /// <param name="session">The session of the end user.</param>
    /// <param name="code">The code the end user presents.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The error code of a refused code, or <see langword="null"/>.</returns>
    private async ValueTask<string?> ConfirmCodeAsync(
        InteractiveSecuritySession session,
        string code,
        CancellationToken cancellationToken
    )
    {
        var proof = await SessionProofs.GetOrDefaultAsync(
            session.OpenIdContext,
            session.SessionId,
            cancellationToken
        );
        if (
            proof
                is not {
                    HasFactor: false,
                    PendingKind: { } pendingKind,
                    PendingFlowId: { } pendingFlowId
                }
            || !SecondFactorCatalog.TryGet(pendingKind, out var factor)
        )
        {
            return null;
        }

        var codeChars = code.AsSpan();
        using var codeSecret = Secret.Create(codeChars);
        var completed = await SecondFactorVerifier.CompleteAsync(
            session.OpenIdContext,
            session.Connection,
            session.Principal,
            session.SubjectId,
            factor,
            pendingFlowId,
            codeSecret,
            cancellationToken
        );
        if (!completed.IsAccepted)
            return completed.Error;

        await SessionProofRecorder.RecordFactorAsync(
            session.OpenIdContext,
            session.Principal,
            session.SessionId
        );
        return null;
    }

    /// <summary>
    /// Authenticates the end user's session and reads whom it names. A request without an active session is redirected
    /// to the login page, which returns to the security page, and the pages are not found for a session whose
    /// connection doesn't resolve.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The session, or the response that refuses the request.</returns>
    private async ValueTask<InteractiveSecurityAccess> ReadSessionAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken
    )
    {
        var authenticated = await AuthenticateSessionAsync(httpContext, cancellationToken);
        if (!authenticated.Succeeded)
        {
            var login = RedirectToLogin(
                httpContext,
                InteractiveAuthenticationDefaults.SecurityPath
            );
            return new InteractiveSecurityAccess(Session: null, login);
        }

        var principal = authenticated.Principal;
        var openIdContext = httpContext.GetOpenIdContext();
        var connection = await ResolveConnectionAsync(openIdContext, principal, cancellationToken);
        var subjectId = openIdContext.GetSubjectId(principal);
        var sessionId = principal.FindFirst(JoseClaimNames.Payload.Sid)?.Value;
        if (
            connection is null
            || string.IsNullOrEmpty(subjectId)
            || string.IsNullOrEmpty(sessionId)
        )
        {
            var notFound = TypedResults.NotFound();
            return new InteractiveSecurityAccess(Session: null, notFound);
        }

        var session = new InteractiveSecuritySession
        {
            OpenIdContext = openIdContext,
            Principal = principal,
            SubjectId = subjectId,
            SessionId = sessionId,
            Connection = connection,
        };
        return new InteractiveSecurityAccess(session, Refusal: null);
    }

    /// <summary>
    /// Reads the end user's session and checks that their account can hold a second factor. The pages are not found for
    /// an end user whose account can't. Each request but the security page's own is authorized here, since only that
    /// page reads the second factors the account holds.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The session, or the response that refuses the request.</returns>
    private async ValueTask<InteractiveSecurityAccess> AuthorizeAsync(
        HttpContext httpContext,
        CancellationToken cancellationToken
    )
    {
        var access = await ReadSessionAsync(httpContext, cancellationToken);
        if (!access.IsGranted)
            return access;

        var canHold = await SecondFactorManager.CanHoldAsync(
            access.Session.OpenIdContext,
            access.Session.Principal,
            cancellationToken
        );
        if (canHold)
            return access;

        var notFound = TypedResults.NotFound();
        return new InteractiveSecurityAccess(Session: null, notFound);
    }

    /// <summary>
    /// Reads the end user's recent proof and decides whether it is complete: the password and, when the account holds
    /// an authenticator, a second factor. The account's second factors are read only when the proof lacks one.
    /// </summary>
    /// <param name="session">The session of the end user.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The proof, whether it is complete and the second factors that can complete it.</returns>
    private async ValueTask<InteractiveProofStatus> ReadProofStatusAsync(
        InteractiveSecuritySession session,
        CancellationToken cancellationToken
    )
    {
        var proof = await SessionProofs.GetOrDefaultAsync(
            session.OpenIdContext,
            session.SessionId,
            cancellationToken
        );
        if (proof is null)
            return new InteractiveProofStatus(Proof: null, IsComplete: false, []);

        if (proof.HasFactor)
            return new InteractiveProofStatus(proof, IsComplete: true, []);

        var held = await SecondFactorVerifier.GetHeldAsync(
            session.OpenIdContext,
            session.Connection,
            session.Principal,
            cancellationToken
        );
        return new InteractiveProofStatus(proof, !held.HoldsAuthenticator, held.Completable);
    }

    /// <summary>
    /// Gets the redirect of a change of second factors that lacks a recent proof of the end user.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="session">The session of the end user.</param>
    /// <param name="returnUrl">The address the confirmation page returns to once the end user is confirmed.</param>
    /// <param name="languageTag">The language tag the form carried, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The redirect to the confirmation page, or <see langword="null"/> when the proof is complete.</returns>
    private async ValueTask<RedirectHttpResult?> GetConfirmRedirectOrDefaultAsync(
        HttpContext httpContext,
        InteractiveSecuritySession session,
        string returnUrl,
        string? languageTag,
        CancellationToken cancellationToken
    )
    {
        var status = await ReadProofStatusAsync(session, cancellationToken);
        return status.IsComplete
            ? null
            : RedirectToConfirm(httpContext, returnUrl, languageTag, error: null);
    }

    /// <summary>
    /// Creates the context an enroller is called with, which binds the enrollment to the end user's session.
    /// </summary>
    /// <param name="session">The session of the end user.</param>
    /// <param name="locale">The locale of the page.</param>
    /// <returns>The context.</returns>
    private static InteractiveSecondFactorEnrollmentContext CreateEnrollmentContext(
        InteractiveSecuritySession session,
        InteractiveLocale locale
    ) =>
        new()
        {
            OpenIdContext = session.OpenIdContext,
            Connection = session.Connection,
            Principal = session.Principal,
            BindingId = session.SessionId,
            Locale = locale,
        };

    /// <summary>
    /// Gets the name of a second factor's kind, which is the kind itself when no registered factor or enroller names
    /// it, as for a credential whose package the host left out.
    /// </summary>
    /// <param name="kind">The kind.</param>
    /// <param name="locale">The language of the page.</param>
    /// <returns>The name of the kind.</returns>
    private string GetKindName(string kind, InteractiveLocale locale)
    {
        if (SecondFactorEnrollers.TryGet(kind, out var enroller))
            return enroller.GetDisplayName(locale);

        return SecondFactorCatalog.TryGet(kind, out var factor)
            ? factor.GetDisplayName(locale)
            : kind;
    }

    /// <summary>
    /// Resolves the address the confirmation page returns to: the requested one when it is local to the server, and the
    /// security page otherwise, so the page is no open redirect.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="requestedReturnUrl">The requested address, or <see langword="null"/>.</param>
    /// <returns>The address.</returns>
    private string ResolveReturnUrl(HttpContext httpContext, string? requestedReturnUrl) =>
        LocalUrl.IsLocal(requestedReturnUrl)
            ? requestedReturnUrl
            : SurfacePaths.GetSurfacePath(
                httpContext,
                InteractiveAuthenticationDefaults.SecurityPath
            );

    /// <summary>
    /// Builds the address of the page that shows and confirms a pending enrollment.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="kind">The kind of the second factor.</param>
    /// <param name="flowId">The handle of the enrollment.</param>
    /// <returns>The address of the page.</returns>
    private string BuildEnrollUrl(HttpContext httpContext, string kind, string flowId)
    {
        var path = SurfacePaths.GetSurfacePath(
            httpContext,
            InteractiveAuthenticationDefaults.SecurityEnrollPath
        );
        var escapedKind = Uri.EscapeDataString(kind);
        var escapedFlowId = Uri.EscapeDataString(flowId);
        return $"{path}?{KindQueryName}={escapedKind}&{FlowQueryName}={escapedFlowId}";
    }

    /// <summary>
    /// Redirects to the page that asks the end user to confirm themselves.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="returnUrl">The address the page returns to once the end user is confirmed.</param>
    /// <param name="languageTag">The language tag the form carried, or <see langword="null"/>.</param>
    /// <param name="error">The error code the page shows, or <see langword="null"/>.</param>
    /// <returns>The redirect to the confirmation page.</returns>
    private RedirectHttpResult RedirectToConfirm(
        HttpContext httpContext,
        string returnUrl,
        string? languageTag,
        string? error
    ) =>
        RedirectToSurfacePage(
            httpContext,
            InteractiveAuthenticationDefaults.SecurityConfirmPath,
            languageTag,
            (ReturnUrlName, returnUrl),
            (ErrorQueryName, error)
        );

    /// <summary>
    /// Redirects to the security page, which says that the second factor is not available.
    /// </summary>
    /// <param name="httpContext">The current request.</param>
    /// <param name="languageTag">The language tag the form carried, or <see langword="null"/>.</param>
    /// <returns>The redirect to the security page.</returns>
    private RedirectHttpResult RedirectToUnavailable(
        HttpContext httpContext,
        string? languageTag
    ) =>
        RedirectToSurfacePage(
            httpContext,
            InteractiveAuthenticationDefaults.SecurityPath,
            languageTag,
            (ErrorQueryName, InteractiveSecondFactorErrors.Unavailable)
        );

    /// <summary>
    /// Redirects to an address local to the server, in a page that renders in the locale the form carried.
    /// </summary>
    /// <param name="returnUrl">The address, which is local to the server.</param>
    /// <param name="languageTag">The language tag the form carried, or <see langword="null"/>.</param>
    /// <returns>The redirect to the address.</returns>
    private static RedirectHttpResult RedirectToReturnUrl(string returnUrl, string? languageTag)
    {
        var location = InteractiveLocaleSelector.AppendUiLocalesQuery(returnUrl, languageTag);
        return TypedResults.Redirect(location);
    }
}
