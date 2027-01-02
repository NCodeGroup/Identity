// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using NCode.Buffers;
using NCode.Identity.AspNetCore;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// Renders the <strong>no-JavaScript</strong> login and consent forms as server-side HTML. The forms carry the same
/// stable element ids and field names the React <c>apps/auth</c> surface uses, so the server-rendered markup is a
/// working baseline on its own: when the single-page bundle is present the form is injected into its <c>#root</c>
/// element and the SPA replaces it on mount (progressive enhancement); when the bundle is absent the form is served
/// standalone. This is what makes the interactive surface driveable by clients that do not execute JavaScript —
/// assistive technology, hardened browsers, and the OpenID conformance suite's headless browser. Every page is written
/// into an <see cref="InteractivePageFrame"/> and rendered in its <see cref="InteractiveLocale"/>: its text comes from
/// the locale's messages, its <c>html</c> element carries the locale's language tag, and its form carries the tag as
/// <c>ui_locales</c> so a page the surface redirects back to renders in the same locale.
/// </summary>
// Each page is written segment by segment into an IBufferWriter<char> — the bundle's head, the page's markup, and the
// bundle's tail — so neither the form nor the combined document is ever composed as a string. See ADR-1402 for the
// locale.
internal static class InteractiveAuthenticationPageRenderer
{
    /// <summary>
    /// The name of the form field and the query parameter that carry the return URL the end user continues to.
    /// </summary>
    public const string ReturnUrlFieldName = "ReturnUrl";

    /// <summary>
    /// The name of the form field and the query parameter that carry the language tag of the locale a page rendered in,
    /// the same name as the authorization request's parameter.
    /// </summary>
    public const string UiLocalesFieldName = OpenIdProtocol.Parameters.UiLocales;

    /// <summary>
    /// The name of the form field and the query parameter that carry the handle of an email code flow.
    /// </summary>
    public const string FlowFieldName = "flow";

    /// <summary>
    /// The name of the form field that carries the one-time code the end user typed.
    /// </summary>
    public const string CodeFieldName = "code";

    /// <summary>
    /// The name of the form field that carries the new password.
    /// </summary>
    public const string NewPasswordFieldName = "new_password";

    /// <summary>
    /// The name of the form field that carries the new password a second time.
    /// </summary>
    public const string ConfirmPasswordFieldName = "confirm_password";

    /// <summary>
    /// The name of the submit button field that carries the action the end user chose.
    /// </summary>
    public const string ActionFieldName = "action";

    /// <summary>
    /// The value of <see cref="ActionFieldName"/> that the login page's cancel button posts, which declines the
    /// authorization request the sign-in serves.
    /// </summary>
    public const string CancelActionValue = "cancel";

    /// <summary>
    /// The value of the action field that asks the sign-in code page for a new code.
    /// </summary>
    public const string ResendActionValue = "resend";

    /// <summary>
    /// The name of the form field that carries the connection a sign-in goes through.
    /// </summary>
    public const string ConnectionFieldName = "connection";

    /// <summary>
    /// The name of the form field that carries the second-factor kind the end user chose.
    /// </summary>
    public const string KindFieldName = "kind";

    /// <summary>
    /// The path of the forgot-password page, relative to the surface the page's base names.
    /// </summary>
    public const string ForgotPasswordFormAction = "password/forgot";

    /// <summary>
    /// The path of the reset-password page, relative to the surface the page's base names.
    /// </summary>
    public const string ResetPasswordFormAction = "password/reset";

    /// <summary>
    /// The path of the sign-in code page, relative to the surface the page's base names.
    /// </summary>
    public const string SignInCodeFormAction = "login/code";

    /// <summary>
    /// The path of the second-factor chooser page, relative to the surface the page's base names.
    /// </summary>
    public const string SecondFactorFormAction = "login/second-factor";

    /// <summary>
    /// The path of the enrollment page of a sign-in, relative to the surface the page's base names.
    /// </summary>
    public const string LoginEnrollFormAction = "login/enroll";

    /// <summary>
    /// The path of the page that sets a second factor up during a sign-in, relative to the surface the page's base
    /// names.
    /// </summary>
    public const string LoginEnrollSetupFormAction = "login/enroll/setup";

    /// <summary>
    /// The path of the security page, relative to the surface the page's base names.
    /// </summary>
    public const string SecurityPageHref = "security";

    /// <summary>
    /// The path of the page that confirms the end user before a change of second factors, relative to the surface the
    /// page's base names.
    /// </summary>
    public const string SecurityConfirmFormAction = "security/confirm";

    /// <summary>
    /// The path of the page that sets a pending second factor up, relative to the surface the page's base names.
    /// </summary>
    public const string SecurityEnrollFormAction = "security/enroll";

    /// <summary>
    /// The path that begins the enrollment of a second factor, relative to the surface the page's base names.
    /// </summary>
    public const string SecurityEnrollBeginFormAction = "security/enroll/begin";

    /// <summary>
    /// The path that removes a second factor, relative to the surface the page's base names.
    /// </summary>
    public const string SecurityRemoveFormAction = "security/remove";

    /// <summary>
    /// The path that renames a second factor, relative to the surface the page's base names.
    /// </summary>
    public const string SecurityRenameFormAction = "security/rename";

    /// <summary>
    /// The name of the form field that carries the identifier of the second factor to remove.
    /// </summary>
    public const string CredentialIdFieldName = "credential_id";

    /// <summary>
    /// The name of the form field that carries the name the end user gives a second factor.
    /// </summary>
    public const string FactorNameFieldName = "name";

    /// <summary>
    /// The <c>data-moment</c> of the moment a second factor was added, by which the bundle finds it.
    /// </summary>
    private const string AddedMomentName = "added";

    /// <summary>
    /// The <c>data-moment</c> of the moment a second factor was last used, by which the bundle finds it.
    /// </summary>
    private const string LastUsedMomentName = "last-used";

    /// <summary>
    /// The format of the UTC instant of a <c>time</c> element's <c>datetime</c>, an ISO 8601 text to the second.
    /// </summary>
    private const string MomentInstantFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    /// <summary>
    /// The format of the UTC date that a <c>time</c> element shows, which reads the same in every locale.
    /// </summary>
    private const string MomentDateFormat = "yyyy-MM-dd";

    /// <summary>
    /// The number of characters to ask the buffer for before a moment or a number is formatted into it.
    /// </summary>
    private const int MaxInvariantTextLength = 32;

    /// <summary>
    /// The name of the form field that carries the end user's password.
    /// </summary>
    public const string PasswordFieldName = "password";

    private const string ConsentPromptPlaceholder = "{0}";

    private const string StandaloneHeadStart = "<!doctype html><html lang=\"";
    private const string StandaloneHeadAfterLanguage = "\"><head><meta charset=\"utf-8\" />";

    private const string StandaloneTitleStart =
        "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\" /><title>";

    private const string StandaloneHeadEnd = "</title></head><body><div id=\"root\">";
    private const string StandaloneTail = "</div></body></html>";

    /// <summary>
    /// The id of the element that a browser-automation locator finds on the pages that continue a redirect sign-in.
    /// </summary>
    private const string ContinueElementId = "redirect-sign-in-continue";

    private const string BrandingStart = "<script type=\"application/json\" id=\"branding\">";
    private const string BrandingEnd = "</script>";

    /// <summary>
    /// The script that submits the form of the self-posting page that continues a redirect sign-in.
    /// </summary>
    internal const string SelfPostScript = "document.forms[0].submit();";

    /// <summary>
    /// Gets the <c>script-src</c> source that allows <see cref="SelfPostScript"/> on the self-posting page.
    /// </summary>
    internal static string SelfPostScriptSource { get; } =
        ContentSecurityPolicySources.Sha256(SelfPostScript);

    /// <summary>
    /// A single requested scope the consent form presents as a checkbox. <paramref name="Checked"/> is the default
    /// selection state — a consent screen pre-selects the requested scopes so <c>Allow</c> authorizes the request, and
    /// the subject unchecks a scope to down-scope the grant.
    /// </summary>
    internal readonly record struct ScopeView(string Value, string? Description, bool Checked);

    /// <summary>
    /// Renders the login page: a native form POST to the login endpoint carrying <c>username</c>, <c>password</c>, the
    /// return URL, and the antiforgery token, with the stable <c>username</c> / <c>password</c> / <c>login</c> ids.
    /// </summary>
    /// <param name="writer">The buffer the page is written to.</param>
    /// <param name="frame">The document the page is written into.</param>
    /// <param name="form">The form the page posts.</param>
    public static void RenderLoginPage(
        IBufferWriter<char> writer,
        InteractivePageFrame frame,
        InteractivePageForm form
    )
    {
        var locale = frame.Locale;
        var messages = locale.Messages;
        WriteHead(writer, frame, messages.SignInTitle);
        // The action is relative to the page, so the form posts to the login endpoint of the tenant that served it.
        Write(writer, "<main class=\"auth-card\"><form method=\"post\" action=\"login\"><h1>");
        WriteEncoded(writer, messages.SignInTitle);
        Write(writer, "</h1>");
        WriteError(writer, form.ErrorMessage);
        WriteStatus(writer, form.StatusMessage);
        WriteHiddenFields(writer, form, locale);
        WriteConnectionField(writer, messages, form);
        Write(writer, "<p><label for=\"username\">");
        WriteEncoded(writer, messages.UsernameLabel);
        Write(
            writer,
            "</label><br />"
                + "<input id=\"username\" name=\"username\" type=\"text\" autocomplete=\"username\" autofocus required /></p>"
                + "<p><label for=\"password\">"
        );
        WriteEncoded(writer, messages.PasswordLabel);
        Write(
            writer,
            "</label><br />"
                + "<input id=\"password\" name=\"password\" type=\"password\" autocomplete=\"current-password\" required /></p>"
                + "<button id=\"login\" name=\"login\" value=\"login\" type=\"submit\">"
        );
        WriteEncoded(writer, messages.SignInButton);
        Write(
            writer,
            "</button><button id=\"login-cancel\" name=\""
                + ActionFieldName
                + "\" value=\""
                + CancelActionValue
                + "\" type=\"submit\" formnovalidate>"
        );
        WriteEncoded(writer, messages.CancelSignInButton);
        Write(writer, "</button>");
        if (!string.IsNullOrEmpty(form.ForgotPasswordHref))
        {
            Write(writer, "<p><a id=\"forgot-password-link\" href=\"");
            WriteEncoded(writer, form.ForgotPasswordHref);
            Write(writer, "\">");
            WriteEncoded(writer, messages.ForgotPasswordLink);
            Write(writer, "</a></p>");
        }
        Write(writer, "</form>");
        foreach (var (name, displayName) in form.RedirectConnections)
        {
            WriteRedirectConnectionForm(writer, frame, form, name, displayName);
        }

        Write(writer, "</main>");
        WriteTail(writer, frame);
    }

    /// <summary>
    /// Writes one form per redirect connection: a post to the connection's start that carries the same hidden fields
    /// the password form does.
    /// </summary>
    /// <param name="writer">The buffer the form is written to.</param>
    /// <param name="frame">The document the page is written into.</param>
    /// <param name="form">The form whose hidden fields the connection's form carries.</param>
    /// <param name="name">The name of the connection.</param>
    /// <param name="displayName">The name of the connection the button shows.</param>
    private static void WriteRedirectConnectionForm(
        IBufferWriter<char> writer,
        InteractivePageFrame frame,
        InteractivePageForm form,
        string name,
        string displayName
    )
    {
        Write(writer, "<form method=\"post\" action=\"");
        var startPath = InteractiveConnectionPaths.GetStartPathFromSurface(name);
        WriteEncoded(writer, frame.SurfaceBase + startPath);
        Write(writer, "\">");
        WriteHiddenFields(writer, form, frame.Locale);
        Write(writer, "<button id=\"connection-");
        WriteEncoded(writer, name);
        Write(writer, "\" type=\"submit\">");
        WriteEncoded(writer, displayName);
        Write(writer, "</button></form>");
    }

    /// <summary>
    /// Renders the forgot-password page: a native form POST to the forgot-password endpoint carrying <c>username</c>,
    /// the return URL, and the antiforgery token, with the stable <c>username</c> / <c>send-code</c> ids.
    /// </summary>
    /// <param name="writer">The buffer the page is written to.</param>
    /// <param name="frame">The document the page is written into.</param>
    /// <param name="form">The form the page posts.</param>
    public static void RenderForgotPasswordPage(
        IBufferWriter<char> writer,
        InteractivePageFrame frame,
        InteractivePageForm form
    )
    {
        var locale = frame.Locale;
        var messages = locale.Messages;
        WriteHead(writer, frame, messages.ForgotPasswordTitle);
        Write(
            writer,
            "<main class=\"auth-card\"><form method=\"post\" action=\""
                + ForgotPasswordFormAction
                + "\"><h1>"
        );
        WriteEncoded(writer, messages.ForgotPasswordTitle);
        Write(writer, "</h1>");
        WriteError(writer, form.ErrorMessage);
        WriteHiddenFields(writer, form, locale);
        WriteConnectionField(writer, messages, form);
        Write(writer, "<p>");
        WriteEncoded(writer, messages.ForgotPasswordPrompt);
        Write(writer, "</p><p><label for=\"username\">");
        WriteEncoded(writer, messages.UsernameLabel);
        Write(
            writer,
            "</label><br />"
                + "<input id=\"username\" name=\"username\" type=\"text\" autocomplete=\"username\" autofocus required /></p>"
                + "<button id=\"send-code\" type=\"submit\">"
        );
        WriteEncoded(writer, messages.SendCodeButton);
        Write(writer, "</button></form></main>");
        WriteTail(writer, frame);
    }

    /// <summary>
    /// Renders the reset-password page: a native form POST to the reset-password endpoint carrying the flow handle,
    /// <c>code</c>, <c>new_password</c>, <c>confirm_password</c>, the return URL, and the antiforgery token, with the
    /// stable <c>code</c> / <c>new_password</c> / <c>confirm_password</c> / <c>reset-password</c> ids.
    /// </summary>
    /// <param name="writer">The buffer the page is written to.</param>
    /// <param name="frame">The document the page is written into.</param>
    /// <param name="form">The form the page posts.</param>
    /// <param name="flowId">The handle of the reset flow the form carries.</param>
    public static void RenderResetPasswordPage(
        IBufferWriter<char> writer,
        InteractivePageFrame frame,
        InteractivePageForm form,
        string flowId
    )
    {
        var locale = frame.Locale;
        var messages = locale.Messages;
        WriteHead(writer, frame, messages.ResetPasswordTitle);
        Write(
            writer,
            "<main class=\"auth-card\"><form method=\"post\" action=\""
                + ResetPasswordFormAction
                + "\"><h1>"
        );
        WriteEncoded(writer, messages.ResetPasswordTitle);
        Write(writer, "</h1>");
        WriteError(writer, form.ErrorMessage);
        WriteHiddenFields(writer, form, locale);
        Write(writer, "<input type=\"hidden\" name=\"" + FlowFieldName + "\" value=\"");
        WriteEncoded(writer, flowId);
        Write(writer, "\" /><p>");
        WriteEncoded(writer, messages.ResetPasswordPrompt);
        Write(writer, "</p><p><label for=\"code\">");
        WriteEncoded(writer, messages.CodeLabel);
        Write(
            writer,
            "</label><br />"
                + "<input id=\"code\" name=\""
                + CodeFieldName
                + "\" type=\"text\" inputmode=\"numeric\" autocomplete=\"one-time-code\" pattern=\"[0-9]{6}\" maxlength=\"6\" autofocus required /></p>"
                + "<p><label for=\"new_password\">"
        );
        WriteEncoded(writer, messages.NewPasswordLabel);
        Write(
            writer,
            "</label><br />"
                + "<input id=\"new_password\" name=\""
                + NewPasswordFieldName
                + "\" type=\"password\" autocomplete=\"new-password\" required /></p>"
                + "<p><label for=\"confirm_password\">"
        );
        WriteEncoded(writer, messages.ConfirmPasswordLabel);
        Write(
            writer,
            "</label><br />"
                + "<input id=\"confirm_password\" name=\""
                + ConfirmPasswordFieldName
                + "\" type=\"password\" autocomplete=\"new-password\" required /></p>"
                + "<button id=\"reset-password\" type=\"submit\">"
        );
        WriteEncoded(writer, messages.ResetPasswordButton);
        Write(writer, "</button></form></main>");
        WriteTail(writer, frame);
    }

    /// <summary>
    /// Renders the sign-in code page: a native form POST to the sign-in code endpoint carrying <c>code</c> and the
    /// antiforgery token, with the stable <c>code</c> / <c>verify</c> / <c>resend</c> ids.
    /// </summary>
    /// <param name="writer">The buffer the page is written to.</param>
    /// <param name="frame">The document the page is written into.</param>
    /// <param name="form">The form the page posts.</param>
    /// <param name="view">The traits of the page the second-factor kind in use decides: whether it delivered the code,
    /// which the page words as a mailed code and lets the end user resend, and whether the page links the
    /// chooser.</param>
    public static void RenderSignInCodePage(
        IBufferWriter<char> writer,
        InteractivePageFrame frame,
        InteractivePageForm form,
        InteractiveSignInCodeView view
    )
    {
        var locale = frame.Locale;
        var messages = locale.Messages;
        var isRecoveryCode = string.Equals(
            view.Kind,
            SecondFactorKinds.RecoveryCode,
            StringComparison.Ordinal
        );
        var title = view.IsDelivered ? messages.SignInCodeTitle : messages.SecondFactorTitle;
        var prompt = view.IsDelivered ? messages.SignInCodePrompt : messages.SecondFactorCodePrompt;
        if (isRecoveryCode)
        {
            prompt = messages.RecoveryCodePrompt;
        }

        WriteHead(writer, frame, title);
        Write(writer, "<main class=\"auth-card\"");
        if (view.Kind is { } kind)
        {
            Write(writer, " data-second-factor-kind=\"");
            WriteEncoded(writer, kind);
            Write(writer, "\"");
        }

        Write(writer, "><form method=\"post\" action=\"" + SignInCodeFormAction + "\"><h1>");
        WriteEncoded(writer, title);
        Write(writer, "</h1>");
        WriteError(writer, form.ErrorMessage);
        WriteStatus(writer, form.StatusMessage);
        WriteAntiforgeryField(writer, form);
        Write(writer, "<input type=\"hidden\" name=\"" + UiLocalesFieldName + "\" value=\"");
        WriteEncoded(writer, locale.LanguageTag);
        if (view.ScriptOptions is { } scriptOptions)
        {
            Write(writer, "\" /><p id=\"passkey-prompt\">");
            WriteEncoded(writer, messages.PasskeySignInPrompt);
            Write(writer, "</p><p id=\"passkey-requires-script\">");
            WriteEncoded(writer, messages.PasskeyRequiresScript);
            Write(writer, "</p><div id=\"webauthn-options\" data-webauthn-options=\"");
            WriteEncoded(writer, scriptOptions);
            Write(
                writer,
                "\" hidden></div><input id=\"code\" name=\""
                    + CodeFieldName
                    + "\" type=\"hidden\" /><button id=\"verify\" type=\"submit\" disabled>"
            );
            WriteEncoded(writer, messages.PasskeyUseButton);
        }
        else
        {
            Write(writer, "\" /><p>");
            WriteEncoded(writer, prompt);
            Write(writer, "</p><p><label for=\"code\">");
            WriteEncoded(writer, messages.CodeLabel);
            var pattern = view.IsDelivered ? " pattern=\"[0-9]{6}\" maxlength=\"6\"" : string.Empty;
            var inputTraits = isRecoveryCode
                ? " autocomplete=\"off\""
                : " inputmode=\"numeric\" autocomplete=\"one-time-code\"" + pattern;
            Write(
                writer,
                "</label><br />"
                    + "<input id=\"code\" name=\""
                    + CodeFieldName
                    + "\" type=\"text\""
                    + inputTraits
                    + " autofocus required /></p>"
                    + "<button id=\"verify\" name=\""
                    + ActionFieldName
                    + "\" value=\"verify\" type=\"submit\">"
            );
            WriteEncoded(writer, messages.VerifyCodeButton);
            if (view.IsDelivered)
            {
                Write(
                    writer,
                    "</button><button id=\"resend\" name=\""
                        + ActionFieldName
                        + "\" value=\""
                        + ResendActionValue
                        + "\" type=\"submit\" formnovalidate>"
                );
                WriteEncoded(writer, messages.ResendCodeButton);
            }
        }

        Write(writer, "</button></form>");
        if (view.OffersOtherKinds)
        {
            Write(writer, "<p><a id=\"other-kinds\" href=\"" + SecondFactorFormAction + "\">");
            WriteEncoded(writer, messages.SecondFactorChooserPrompt);
            Write(writer, "</a></p>");
        }

        Write(writer, "</main>");
        WriteTail(writer, frame);
    }

    /// <summary>
    /// Renders the second-factor chooser page: a native form POST to the chooser endpoint with a button per offered
    /// kind, each carrying the kind as the <c>kind</c> field and the antiforgery token.
    /// </summary>
    /// <param name="writer">The buffer the page is written to.</param>
    /// <param name="frame">The document the page is written into.</param>
    /// <param name="form">The form the page posts.</param>
    /// <param name="options">The kinds the end user can choose from, each with its label.</param>
    public static void RenderSecondFactorChooserPage(
        IBufferWriter<char> writer,
        InteractivePageFrame frame,
        InteractivePageForm form,
        IReadOnlyList<InteractiveSecondFactorOption> options
    )
    {
        var locale = frame.Locale;
        var messages = locale.Messages;
        WriteHead(writer, frame, messages.SecondFactorTitle);
        Write(
            writer,
            "<main class=\"auth-card\"><form method=\"post\" action=\""
                + SecondFactorFormAction
                + "\"><h1>"
        );
        WriteEncoded(writer, messages.SecondFactorTitle);
        Write(writer, "</h1>");
        WriteError(writer, form.ErrorMessage);
        WriteAntiforgeryField(writer, form);
        Write(writer, "<input type=\"hidden\" name=\"" + UiLocalesFieldName + "\" value=\"");
        WriteEncoded(writer, locale.LanguageTag);
        Write(writer, "\" /><p>");
        WriteEncoded(writer, messages.SecondFactorChooserPrompt);
        Write(writer, "</p>");
        foreach (var option in options)
        {
            Write(
                writer,
                option.RequiresScript
                    ? "<p hidden><button name=\"" + KindFieldName + "\" type=\"submit\" value=\""
                    : "<p><button name=\"" + KindFieldName + "\" type=\"submit\" value=\""
            );
            WriteEncoded(writer, option.Kind);
            Write(writer, "\">");
            WriteEncoded(writer, option.DisplayName);
            Write(writer, "</button></p>");
        }

        Write(writer, "</form></main>");
        WriteTail(writer, frame);
    }

    /// <summary>
    /// Renders the security page: the second factors the end user holds, each with a form that removes it, and a form
    /// with a button per kind the end user can add. The bundle reads the same list from the page's <c>data-</c>
    /// attributes and <c>time</c> elements.
    /// </summary>
    /// <param name="writer">The buffer the page is written to.</param>
    /// <param name="frame">The document the page is written into.</param>
    /// <param name="form">The antiforgery token the forms echo and the messages above them.</param>
    /// <param name="view">The second factors the page lists and the kinds it offers.</param>
    // See ADR-1566.
    public static void RenderSecurityPage(
        IBufferWriter<char> writer,
        InteractivePageFrame frame,
        InteractivePageForm form,
        InteractiveSecurityView view
    )
    {
        var locale = frame.Locale;
        var messages = locale.Messages;
        WriteHead(writer, frame, messages.SecurityTitle);
        Write(writer, "<main class=\"auth-card\" id=\"security\"><h1>");
        WriteEncoded(writer, messages.SecurityTitle);
        Write(writer, "</h1>");
        WriteError(writer, form.ErrorMessage);
        WriteStatus(writer, form.StatusMessage);
        Write(writer, "<p>");
        WriteEncoded(writer, messages.SecurityPrompt);
        Write(writer, "</p><h2>");
        WriteEncoded(writer, messages.SecurityFactorsTitle);
        Write(writer, "</h2>");
        if (view.Factors.Count == 0)
        {
            Write(writer, "<p id=\"no-second-factors\">");
            WriteEncoded(writer, messages.SecurityNoFactors);
            Write(writer, "</p>");
        }
        else
        {
            Write(writer, "<ul id=\"second-factors\">");
            foreach (var factor in view.Factors)
            {
                WriteSecurityFactor(writer, form, locale, factor);
            }

            Write(writer, "</ul>");
        }

        if (view.IsMissingRecoveryCodes)
        {
            Write(writer, "<p id=\"recovery-codes-missing\">");
            WriteEncoded(writer, messages.RecoveryCodesMissing);
            Write(writer, "</p>");
        }

        if (view.Kinds.Count > 0)
        {
            Write(writer, "<h2>");
            WriteEncoded(writer, messages.SecurityAddTitle);
            Write(
                writer,
                "</h2><form id=\"add-second-factor\" method=\"post\" action=\""
                    + SecurityEnrollBeginFormAction
                    + "\">"
            );
            WriteTokenFields(writer, form, locale);
            WriteKindButtons(writer, view.Kinds, messages.RecoveryCodesGenerateButton);
            Write(writer, "</form>");
        }

        Write(writer, "<p><a href=\"./\">");
        WriteEncoded(writer, messages.BackToAccountLink);
        Write(writer, "</a></p></main>");
        WriteTail(writer, frame);
    }

    /// <summary>
    /// Writes one second factor of the security page with the form that removes it. The moments are written in UTC.
    /// </summary>
    /// <param name="writer">The buffer the item is written to.</param>
    /// <param name="form">The antiforgery token the form echoes.</param>
    /// <param name="locale">The language of the page.</param>
    /// <param name="factor">The second factor.</param>
    private static void WriteSecurityFactor(
        IBufferWriter<char> writer,
        InteractivePageForm form,
        InteractiveLocale locale,
        InteractiveSecurityFactor factor
    )
    {
        var messages = locale.Messages;
        var credential = factor.Credential;
        Write(writer, "<li data-credential-id=\"");
        WriteEncoded(writer, credential.CredentialId);
        Write(writer, credential.IsSuspended ? "\" data-suspended><strong>" : "\"><strong>");
        WriteEncoded(writer, credential.Name);
        Write(writer, "</strong> <span>");
        WriteEncoded(writer, factor.KindName);
        Write(writer, "</span><br />");
        WriteEncoded(writer, messages.SecurityAddedLabel);
        WriteMoment(writer, AddedMomentName, credential.CreatedWhen);
        Write(writer, "<br />");
        WriteEncoded(writer, messages.SecurityLastUsedLabel);
        if (credential.LastUsedWhen is { } lastUsedWhen)
        {
            WriteMoment(writer, LastUsedMomentName, lastUsedWhen);
        }
        else
        {
            Write(writer, ": ");
            WriteEncoded(writer, messages.SecurityNeverUsed);
        }

        if (credential.IsSuspended)
        {
            Write(writer, "<br /><em>");
            WriteEncoded(writer, messages.SecuritySuspended);
            Write(writer, "</em>");
        }

        Write(writer, "<form method=\"post\" action=\"" + SecurityRemoveFormAction + "\">");
        WriteTokenFields(writer, form, locale);
        Write(writer, "<input type=\"hidden\" name=\"" + CredentialIdFieldName + "\" value=\"");
        WriteEncoded(writer, credential.CredentialId);
        Write(writer, "\" /><button type=\"submit\">");
        WriteEncoded(writer, messages.SecurityRemoveButton);
        Write(writer, "</button></form>");

        Write(
            writer,
            "<form method=\"post\" action=\"" + SecurityRenameFormAction + "\" class=\"rename\">"
        );
        WriteTokenFields(writer, form, locale);
        Write(writer, "<input type=\"hidden\" name=\"" + CredentialIdFieldName + "\" value=\"");
        WriteEncoded(writer, credential.CredentialId);
        var maxNameLength = InteractiveSecondFactorCredential.MaxNameLength.ToString(
            CultureInfo.InvariantCulture
        );
        Write(
            writer,
            "\" /><input name=\""
                + FactorNameFieldName
                + "\" type=\"text\" maxlength=\""
                + maxNameLength
                + "\" value=\""
        );
        WriteEncoded(writer, credential.Name);
        Write(writer, "\" aria-label=\"");
        WriteEncoded(writer, messages.FactorNameLabel);
        Write(writer, "\" /><button type=\"submit\">");
        WriteEncoded(writer, messages.SecurityRenameButton);
        Write(writer, "</button></form>");

        if (credential.RemainingCodes is { } remainingCodes)
        {
            Write(writer, "<br /><span data-remaining-codes=\"");
            WriteInvariant(writer, remainingCodes, format: default);
            Write(writer, "\">");
            var remainingText = string.Format(
                CultureInfo.InvariantCulture,
                messages.RecoveryCodesRemainingFormat,
                remainingCodes
            );
            WriteEncoded(writer, remainingText);
            Write(writer, "</span>");
        }

        if (credential.IsRegisteredElsewhere)
        {
            Write(writer, "<em data-registered-elsewhere>");
            WriteEncoded(writer, messages.PasskeyOtherAddress);
            Write(writer, "</em>");
        }

        Write(writer, "</li>");
    }

    /// <summary>
    /// Writes a moment after its label, as a <c>time</c> element whose text is its UTC date.
    /// </summary>
    /// <param name="writer">The buffer the moment is written to.</param>
    /// <param name="name">The name the element's <c>data-moment</c> attribute carries.</param>
    /// <param name="moment">The moment.</param>
    private static void WriteMoment(IBufferWriter<char> writer, string name, DateTimeOffset moment)
    {
        var utc = moment.UtcDateTime;
        Write(writer, ": <time data-moment=\"" + name + "\" datetime=\"");
        WriteInvariant(writer, utc, MomentInstantFormat);
        Write(writer, "\">");
        WriteInvariant(writer, utc, MomentDateFormat);
        Write(writer, "</time>");
    }

    /// <summary>
    /// Writes a submit button for each second-factor kind, which posts the kind. The button of a kind that only the
    /// bundle's page can offer is hidden until the bundle draws it.
    /// </summary>
    /// <param name="writer">The buffer the buttons are written to.</param>
    /// <param name="kinds">The kinds, each with its label.</param>
    /// <param name="recoveryCodesLabel">The label of the recovery codes' button, or <see langword="null"/> to use the
    /// kind's own label.</param>
    private static void WriteKindButtons(
        IBufferWriter<char> writer,
        IReadOnlyList<InteractiveSecondFactorOption> kinds,
        string? recoveryCodesLabel = null
    )
    {
        foreach (var kind in kinds)
        {
            Write(
                writer,
                kind.RequiresScript
                    ? "<p hidden><button name=\"" + KindFieldName + "\" type=\"submit\" value=\""
                    : "<p><button name=\"" + KindFieldName + "\" type=\"submit\" value=\""
            );
            WriteEncoded(writer, kind.Kind);
            Write(writer, "\">");
            var isRecoveryCodes = kind.Kind == SecondFactorKinds.RecoveryCode;
            var label =
                isRecoveryCodes && recoveryCodesLabel is not null
                    ? recoveryCodesLabel
                    : kind.DisplayName;
            WriteEncoded(writer, label);
            Write(writer, "</button></p>");
        }
    }

    /// <summary>
    /// Renders the page that confirms the end user before a change of second factors: a form that posts the password,
    /// or one that posts the code of a second factor, and a button per kind when the end user has a choice.
    /// </summary>
    /// <param name="writer">The buffer the page is written to.</param>
    /// <param name="frame">The document the page is written into.</param>
    /// <param name="form">The form the page posts, whose return URL is the page the end user came from.</param>
    /// <param name="view">What the page asks for.</param>
    // See ADR-1566.
    public static void RenderSecurityConfirmPage(
        IBufferWriter<char> writer,
        InteractivePageFrame frame,
        InteractivePageForm form,
        InteractiveSecurityConfirmView view
    )
    {
        var locale = frame.Locale;
        var messages = locale.Messages;
        WriteHead(writer, frame, messages.SecondFactorTitle);
        Write(writer, "<main class=\"auth-card\" id=\"security-confirm\"><h1>");
        WriteEncoded(writer, messages.SecondFactorTitle);
        Write(writer, "</h1>");
        WriteError(writer, form.ErrorMessage);
        const string formStart =
            "<form method=\"post\" action=\"" + SecurityConfirmFormAction + "\">";
        if (view.AsksForPassword)
        {
            Write(writer, formStart);
            WriteHiddenFields(writer, form, locale);
            Write(writer, "<p>");
            WriteEncoded(writer, messages.SecurityConfirmPrompt);
            Write(writer, "</p><p><label for=\"password\">");
            WriteEncoded(writer, messages.PasswordLabel);
            Write(
                writer,
                "</label><br /><input id=\"password\" name=\""
                    + PasswordFieldName
                    + "\" type=\"password\" autocomplete=\"current-password\" autofocus required /></p>"
                    + "<button id=\"confirm-password\" type=\"submit\">"
            );
            WriteEncoded(writer, messages.ContinueButton);
            Write(writer, "</button></form>");
        }

        if (view.AsksForCode)
        {
            Write(writer, formStart);
            WriteHiddenFields(writer, form, locale);
            if (view.ScriptOptions is { } scriptOptions)
            {
                Write(writer, "<p id=\"passkey-prompt\">");
                WriteEncoded(writer, messages.PasskeySignInPrompt);
                Write(writer, "</p><p id=\"passkey-requires-script\">");
                WriteEncoded(writer, messages.PasskeyRequiresScript);
                Write(writer, "</p><div id=\"webauthn-options\" data-webauthn-options=\"");
                WriteEncoded(writer, scriptOptions);
                Write(
                    writer,
                    "\" hidden></div><input id=\"code\" name=\""
                        + CodeFieldName
                        + "\" type=\"hidden\" /><button id=\"confirm-code\" type=\"submit\" disabled>"
                );
                WriteEncoded(writer, messages.PasskeyUseButton);
                Write(writer, "</button></form>");
            }
            else
            {
                Write(writer, "<p>");
                WriteEncoded(writer, messages.SecurityConfirmCodePrompt);
                Write(writer, "</p><p><label for=\"code\">");
                WriteEncoded(writer, messages.CodeLabel);
                Write(
                    writer,
                    "</label><br /><input id=\"code\" name=\""
                        + CodeFieldName
                        + "\" type=\"text\" autocomplete=\"one-time-code\" autofocus required /></p>"
                        + "<button id=\"confirm-code\" type=\"submit\">"
                );
                WriteEncoded(writer, messages.VerifyCodeButton);
                Write(writer, "</button></form>");
            }
        }

        if (view.Kinds.Count > 0)
        {
            Write(writer, "<p>");
            WriteEncoded(writer, messages.SecondFactorChooserPrompt);
            Write(writer, "</p>" + formStart);
            WriteHiddenFields(writer, form, locale);
            WriteKindButtons(writer, view.Kinds);
            Write(writer, "</form>");
        }

        Write(writer, "<p><a href=\"./\">");
        WriteEncoded(writer, messages.BackToAccountLink);
        Write(writer, "</a></p></main>");
        WriteTail(writer, frame);
    }

    /// <summary>
    /// Renders the page that sets a pending second factor up: the setup key and the setup URI as text, and a form that
    /// posts the confirming code and the name of the second factor. The bundle draws the URI as a QR code as well.
    /// </summary>
    /// <param name="writer">The buffer the page is written to, which is sensitive because the page holds the
    /// secret.</param>
    /// <param name="frame">The document the page is written into.</param>
    /// <param name="form">The antiforgery token the form echoes and the message above it.</param>
    /// <param name="view">The pending second factor.</param>
    // See ADR-1567.
    public static void RenderSecurityEnrollPage(
        IBufferWriter<char> writer,
        InteractivePageFrame frame,
        InteractivePageForm form,
        InteractiveSecurityEnrollView view
    )
    {
        var locale = frame.Locale;
        var messages = locale.Messages;
        WriteHead(writer, frame, view.KindName);
        Write(writer, "<main class=\"auth-card\" id=\"security-enroll\"><h1>");
        WriteEncoded(writer, view.KindName);
        Write(writer, "</h1>");
        WriteError(writer, form.ErrorMessage);
        var scriptOptions = view.Setup.ScriptOptions;
        if (scriptOptions is not null)
        {
            Write(writer, "<p id=\"passkey-prompt\">");
            WriteEncoded(writer, messages.PasskeyEnrollPrompt);
            Write(writer, "</p><p id=\"passkey-requires-script\">");
            WriteEncoded(writer, messages.PasskeyRequiresScript);
            Write(writer, "</p><div id=\"webauthn-options\" data-webauthn-options=\"");
            WriteEncoded(writer, scriptOptions);
            Write(writer, "\" hidden></div>");
        }
        else
        {
            Write(writer, "<p>");
            WriteEncoded(writer, messages.SecurityEnrollPrompt);
            Write(writer, "</p>");
            if (view.Setup.SetupKey is { } key)
            {
                Write(writer, "<p>");
                WriteEncoded(writer, messages.SetupKeyLabel);
                Write(writer, "<br /><code id=\"setup-key\">");
                var setupKey = key.Reveal();
                WriteEncoded(writer, setupKey);
                Write(writer, "</code></p>");
            }

            if (view.Setup.SetupUri is { } uri)
            {
                Write(writer, "<p>");
                WriteEncoded(writer, messages.SetupUriLabel);
                Write(writer, "<br /><code id=\"setup-uri\">");
                var setupUri = uri.Reveal();
                WriteEncoded(writer, setupUri);
                Write(writer, "</code></p>");
            }
        }

        Write(writer, "<form method=\"post\" action=\"");
        WriteEncoded(writer, view.FormAction);
        Write(writer, "\">");
        WriteTokenFields(writer, form, locale);
        Write(writer, "<input type=\"hidden\" name=\"" + KindFieldName + "\" value=\"");
        WriteEncoded(writer, view.Kind);
        Write(writer, "\" /><input type=\"hidden\" name=\"" + FlowFieldName + "\" value=\"");
        WriteEncoded(writer, view.FlowId);
        if (scriptOptions is not null)
        {
            Write(
                writer,
                "\" /><input id=\"code\" name=\""
                    + CodeFieldName
                    + "\" type=\"hidden\" /><p><label for=\"factor-name\">"
            );
        }
        else
        {
            Write(writer, "\" /><p><label for=\"code\">");
            WriteEncoded(writer, messages.CodeLabel);
            Write(
                writer,
                "</label><br /><input id=\"code\" name=\""
                    + CodeFieldName
                    + "\" type=\"text\" inputmode=\"numeric\" autocomplete=\"one-time-code\" autofocus required /></p>"
                    + "<p><label for=\"factor-name\">"
            );
        }

        WriteEncoded(writer, messages.FactorNameLabel);
        Write(
            writer,
            "</label><br /><input id=\"factor-name\" name=\""
                + FactorNameFieldName
                + "\" type=\"text\" autocomplete=\"off\" maxlength=\""
        );
        WriteInvariant(writer, view.MaxNameLength, format: default);
        Write(writer, "\" value=\"");
        WriteEncoded(writer, view.KindName);
        if (scriptOptions is not null)
        {
            Write(writer, "\" /></p><button id=\"enroll\" type=\"submit\" disabled>");
            WriteEncoded(writer, messages.PasskeyCreateButton);
        }
        else
        {
            Write(writer, "\" /></p><button id=\"enroll\" type=\"submit\">");
            WriteEncoded(writer, messages.SecurityEnrollButton);
        }

        Write(writer, "</button></form>");
        if (view.FormAction == SecurityEnrollFormAction)
        {
            Write(writer, "<p><a href=\"" + SecurityPageHref + "\">");
            WriteEncoded(writer, messages.SecurityTitle);
            Write(writer, "</a></p>");
        }

        Write(writer, "</main>");
        WriteTail(writer, frame);
    }

    /// <summary>
    /// Renders the enrollment page of a sign-in: a native form POST to the enrollment endpoint with a button per kind
    /// the end user can set up, each carrying the kind as the <c>kind</c> field and the antiforgery token.
    /// </summary>
    /// <param name="writer">The buffer the page is written to.</param>
    /// <param name="frame">The document the page is written into.</param>
    /// <param name="form">The form the page posts.</param>
    /// <param name="options">The kinds the end user can set up, each with its label.</param>
    // See ADR-1566.
    public static void RenderSignInEnrollPage(
        IBufferWriter<char> writer,
        InteractivePageFrame frame,
        InteractivePageForm form,
        IReadOnlyList<InteractiveSecondFactorOption> options
    )
    {
        var locale = frame.Locale;
        var messages = locale.Messages;
        WriteHead(writer, frame, messages.SecurityAddTitle);
        Write(
            writer,
            "<main class=\"auth-card\" id=\"login-enroll\"><form method=\"post\" action=\""
                + LoginEnrollFormAction
                + "\"><h1>"
        );
        WriteEncoded(writer, messages.SecurityAddTitle);
        Write(writer, "</h1>");
        WriteError(writer, form.ErrorMessage);
        WriteAntiforgeryField(writer, form);
        Write(writer, "<input type=\"hidden\" name=\"" + UiLocalesFieldName + "\" value=\"");
        WriteEncoded(writer, locale.LanguageTag);
        Write(writer, "\" /><p>");
        WriteEncoded(writer, messages.EnrollRequiredPrompt);
        Write(writer, "</p>");
        WriteKindButtons(writer, options);
        Write(writer, "</form></main>");
        WriteTail(writer, frame);
    }

    /// <summary>
    /// Renders the page that shows a new set of recovery codes once: the codes as an ordered list and a link back to
    /// the security page.
    /// </summary>
    /// <param name="writer">The buffer the page is written to, which is sensitive because the page holds the
    /// codes.</param>
    /// <param name="frame">The document the page is written into.</param>
    /// <param name="kindName">The name of the recovery codes' kind.</param>
    /// <param name="codes">The codes, one per line.</param>
    // See ADR-1567.
    public static void RenderRecoveryCodesPage(
        IBufferWriter<char> writer,
        InteractivePageFrame frame,
        string kindName,
        Secret<char> codes
    )
    {
        var messages = frame.Locale.Messages;
        WriteHead(writer, frame, kindName);
        Write(writer, "<main class=\"auth-card\" id=\"recovery-codes-page\"><h1>");
        WriteEncoded(writer, kindName);
        Write(writer, "</h1><p>");
        WriteEncoded(writer, messages.RecoveryCodesPrompt);
        Write(writer, "</p><ol id=\"recovery-codes\">");
        var revealed = codes.Reveal();
        while (!revealed.IsEmpty)
        {
            var end = revealed.IndexOfAny('\r', '\n');
            var line = end < 0 ? revealed : revealed[..end];
            revealed = end < 0 ? default : revealed[(end + 1)..];
            if (line.IsEmpty)
                continue;

            Write(writer, "<li><code>");
            WriteEncoded(writer, line);
            Write(writer, "</code></li>");
        }

        Write(writer, "</ol><p><a href=\"" + SecurityPageHref + "\">");
        WriteEncoded(writer, messages.SecurityTitle);
        Write(writer, "</a></p></main>");
        WriteTail(writer, frame);
    }

    /// <summary>
    /// Renders the consent page: a per-scope checkbox over the requested scopes and allow/deny submit buttons with the
    /// stable <c>consent-allow</c> / <c>consent-deny</c> ids, posting to the consent endpoint.
    /// </summary>
    /// <param name="writer">The buffer the page is written to.</param>
    /// <param name="frame">The document the page is written into.</param>
    /// <param name="form">The form the page posts.</param>
    /// <param name="appName">The name of the application that requests access.</param>
    /// <param name="scopes">The requested scopes, each presented as a checkbox.</param>
    public static void RenderConsentPage(
        IBufferWriter<char> writer,
        InteractivePageFrame frame,
        InteractivePageForm form,
        string appName,
        IReadOnlyList<ScopeView> scopes
    )
    {
        var locale = frame.Locale;
        var messages = locale.Messages;
        WriteHead(writer, frame, messages.AuthorizeAccessTitle);
        Write(writer, "<main class=\"auth-card\"><form method=\"post\" action=\"consent\"><h1>");
        WriteEncoded(writer, messages.AuthorizeAccessTitle);
        Write(writer, "</h1><p>");
        WriteConsentPrompt(writer, messages.ConsentPromptFormat, appName);
        Write(writer, "</p>");
        foreach (var scope in scopes)
        {
            var label = string.IsNullOrEmpty(scope.Description) ? scope.Value : scope.Description;
            Write(writer, "<p><label><input type=\"checkbox\" name=\"scope\" value=\"");
            WriteEncoded(writer, scope.Value);
            Write(writer, scope.Checked ? "\" checked /> " : "\" /> ");
            WriteEncoded(writer, label);
            Write(writer, "</label></p>");
        }
        WriteHiddenFields(writer, form, locale);
        Write(
            writer,
            "<button id=\"consent-deny\" name=\""
                + ActionFieldName
                + "\" value=\"deny\" type=\"submit\">"
        );
        WriteEncoded(writer, messages.DenyButton);
        Write(
            writer,
            "</button><button id=\"consent-allow\" name=\""
                + ActionFieldName
                + "\" value=\"allow\" type=\"submit\">"
        );
        WriteEncoded(writer, messages.AllowButton);
        Write(writer, "</button></form></main>");
        WriteTail(writer, frame);
    }

    /// <summary>
    /// Renders the logout confirmation page: a form with stable <c>logout-confirm</c> / <c>logout-cancel</c> submit
    /// buttons, posting to the logout confirmation endpoint.
    /// </summary>
    /// <param name="writer">The buffer the page is written to.</param>
    /// <param name="frame">The document the page is written into.</param>
    /// <param name="form">The form the page posts.</param>
    public static void RenderLogoutConfirmationPage(
        IBufferWriter<char> writer,
        InteractivePageFrame frame,
        InteractivePageForm form
    )
    {
        var locale = frame.Locale;
        var messages = locale.Messages;
        WriteHead(writer, frame, messages.SignOutTitle);
        Write(
            writer,
            "<main class=\"auth-card\"><form method=\"post\" action=\"logout/confirm\"><h1>"
        );
        WriteEncoded(writer, messages.SignOutTitle);
        Write(writer, "</h1><p>");
        WriteEncoded(writer, messages.SignOutQuestion);
        Write(writer, "</p>");
        WriteHiddenFields(writer, form, locale);
        Write(
            writer,
            "<button id=\"logout-cancel\" name=\""
                + ActionFieldName
                + "\" value=\"cancel\" type=\"submit\">"
        );
        WriteEncoded(writer, messages.StaySignedInButton);
        Write(
            writer,
            "</button><button id=\"logout-confirm\" name=\""
                + ActionFieldName
                + "\" value=\"logout\" type=\"submit\">"
        );
        WriteEncoded(writer, messages.SignOutButton);
        Write(writer, "</button></form></main>");
        WriteTail(writer, frame);
    }

    /// <summary>
    /// Renders the non-redirectable authorization error page shown to the resource owner when the authorize endpoint
    /// cannot safely redirect the error back to the client (an unregistered <c>redirect_uri</c> or an unresolvable
    /// <c>client_id</c>; OpenID Connect Core §3.1.2.4). The error code is rendered as the text of a stable
    /// <c>authorization-error</c> element (plus a <c>data-error-code</c> attribute) so automation — including the
    /// OpenID conformance suite's <c>oidcc-ensure-registered-redirect-uri</c> browser task — can assert on it.
    /// </summary>
    /// <param name="writer">The buffer the page is written to.</param>
    /// <param name="frame">The document the page is written into.</param>
    /// <param name="errorCode">The error code, such as <c>invalid_client</c>.</param>
    /// <param name="errorDescription">The human-readable error description, or <see langword="null"/> for none.</param>
    public static void RenderErrorPage(
        IBufferWriter<char> writer,
        InteractivePageFrame frame,
        string errorCode,
        string? errorDescription
    )
    {
        var locale = frame.Locale;
        var messages = locale.Messages;
        WriteHead(writer, frame, messages.AuthorizationErrorTitle);
        Write(writer, "<main class=\"auth-card\"><h1>");
        WriteEncoded(writer, messages.AuthorizationErrorTitle);
        Write(
            writer,
            "</h1><p id=\"authorization-error\" role=\"alert\" class=\"auth-error\" data-error-code=\""
        );
        WriteEncoded(writer, errorCode);
        Write(writer, "\">");
        WriteEncoded(writer, errorCode);
        Write(writer, "</p>");
        if (!string.IsNullOrEmpty(errorDescription))
        {
            Write(
                writer,
                "<p id=\"authorization-error-description\" class=\"auth-error-description\">"
            );
            WriteEncoded(writer, errorDescription);
            Write(writer, "</p>");
        }
        Write(writer, "</main>");
        WriteTail(writer, frame);
    }

    /// <summary>
    /// Renders the page a browser shows when a rate limit refuses a page navigation to the surface: a heading and a
    /// stable <c>rate-limited</c> alert that tells the end user to wait and try again. The page is written into a
    /// standalone frame, without the bundle, because the bundle would draw the page of the refused route over it.
    /// </summary>
    /// <param name="writer">The buffer the page is written to.</param>
    /// <param name="frame">The document the page is written into.</param>
    // See ADR-1246.
    public static void RenderTooManyRequestsPage(
        IBufferWriter<char> writer,
        InteractivePageFrame frame
    )
    {
        var messages = frame.Locale.Messages;
        WriteHead(writer, frame, messages.TooManyRequestsTitle);
        Write(writer, "<main class=\"auth-card\"><h1>");
        WriteEncoded(writer, messages.TooManyRequestsTitle);
        Write(writer, "</h1><p id=\"rate-limited\" role=\"alert\" class=\"auth-error\">");
        WriteEncoded(writer, messages.TooManyRequestsMessage);
        Write(writer, "</p></main>");
        WriteTail(writer, frame);
    }

    /// <summary>
    /// Renders the page that posts a redirect sign-in's fields to the callback: a form of hidden inputs that a script
    /// submits at once, with a continue button for a browser that runs no script. The page is written into a standalone
    /// frame, without the bundle, because the bundle would draw the page of its own route over it.
    /// </summary>
    /// <param name="writer">The buffer the page is written to.</param>
    /// <param name="frame">The document the page is written into.</param>
    /// <param name="action">The address the form posts to.</param>
    /// <param name="fields">The hidden fields the form carries, in order.</param>
    /// <exception cref="ArgumentException">The frame has the bundle.</exception>
    // See ADR-1562.
    public static void RenderSelfPostPage(
        IBufferWriter<char> writer,
        InteractivePageFrame frame,
        string action,
        IReadOnlyList<KeyValuePair<string, string>> fields
    )
    {
        ThrowIfBundled(frame);

        var messages = frame.Locale.Messages;
        WriteHead(writer, frame, messages.SignInTitle);
        Write(
            writer,
            "<main class=\"auth-card\"><form id=\""
                + ContinueElementId
                + "\" method=\"post\" action=\""
        );
        WriteEncoded(writer, action);
        Write(writer, "\">");
        foreach (var field in fields)
        {
            Write(writer, "<input type=\"hidden\" name=\"");
            WriteEncoded(writer, field.Key);
            Write(writer, "\" value=\"");
            WriteEncoded(writer, field.Value);
            Write(writer, "\" />");
        }

        Write(writer, "<noscript><p>");
        WriteEncoded(writer, messages.ConnectionContinuePrompt);
        Write(writer, "</p><button type=\"submit\">");
        WriteEncoded(writer, messages.ConnectionContinueButton);
        Write(writer, "</button></noscript></form><script>");
        Write(writer, SelfPostScript);
        Write(writer, "</script></main>");
        WriteTail(writer, frame);
    }

    /// <summary>
    /// Renders the page that refreshes the browser to the next step of a redirect sign-in, with a link for a browser
    /// that does not follow the refresh. The page is written into a standalone frame, without the bundle, because the
    /// bundle would draw the page of its own route over it.
    /// </summary>
    /// <param name="writer">The buffer the page is written to.</param>
    /// <param name="frame">The document the page is written into.</param>
    /// <param name="href">The address the page refreshes to.</param>
    /// <exception cref="ArgumentException">The frame has the bundle.</exception>
    // See ADR-1562.
    public static void RenderRefreshPage(
        IBufferWriter<char> writer,
        InteractivePageFrame frame,
        string href
    )
    {
        ThrowIfBundled(frame);

        var messages = frame.Locale.Messages;
        WriteHead(writer, frame, messages.SignInTitle, href);
        Write(writer, "<main class=\"auth-card\"><p><a id=\"" + ContinueElementId + "\" href=\"");
        WriteEncoded(writer, href);
        Write(writer, "\">");
        WriteEncoded(writer, messages.ConnectionContinuePrompt);
        Write(writer, "</a></p></main>");
        WriteTail(writer, frame);
    }

    /// <summary>
    /// Throws when the frame carries the bundle's shell: a page that continues a redirect sign-in is written without
    /// the bundle.
    /// </summary>
    /// <param name="frame">The document the page is written into.</param>
    /// <exception cref="ArgumentException">The frame has the bundle.</exception>
    private static void ThrowIfBundled(InteractivePageFrame frame)
    {
        if (frame.Shell is not null)
        {
            throw new ArgumentException(
                "A page that continues a redirect sign-in is written without the bundle.",
                nameof(frame)
            );
        }
    }

    /// <summary>
    /// Renders a page the single-page bundle draws entirely (the account, applications, and sessions pages): the
    /// bundle's document with its base set to the surface beneath the tenant and its mount point left empty.
    /// </summary>
    /// <param name="writer">The buffer the page is written to.</param>
    /// <param name="frame">The document the page is written into, whose <see cref="InteractivePageFrame.Shell"/> is the
    /// bundle's split <c>index.html</c>.</param>
    /// <exception cref="ArgumentException">The frame has no bundle.</exception>
    public static void RenderBundlePage(IBufferWriter<char> writer, InteractivePageFrame frame)
    {
        if (frame.Shell is null)
        {
            throw new ArgumentException(
                "A page the bundle draws needs the bundle's document.",
                nameof(frame)
            );
        }

        WriteHead(writer, frame, title: string.Empty);
        WriteTail(writer, frame);
    }

    /// <summary>
    /// Writes the paragraph that shows the error message, or nothing when there is no message.
    /// </summary>
    /// <param name="writer">The writer of the page.</param>
    /// <param name="errorMessage">The message to show, or <see langword="null"/> when there is no error.</param>
    private static void WriteError(IBufferWriter<char> writer, string? errorMessage)
    {
        if (string.IsNullOrEmpty(errorMessage))
        {
            return;
        }

        Write(writer, "<p id=\"error\" role=\"alert\" class=\"auth-error\">");
        WriteEncoded(writer, errorMessage);
        Write(writer, "</p>");
    }

    /// <summary>
    /// Writes the paragraph that shows the status message, or nothing when there is no message.
    /// </summary>
    /// <param name="writer">The writer of the page.</param>
    /// <param name="statusMessage">The message to show, or <see langword="null"/> when there is no status.</param>
    private static void WriteStatus(IBufferWriter<char> writer, string? statusMessage)
    {
        if (string.IsNullOrEmpty(statusMessage))
        {
            return;
        }

        Write(writer, "<p id=\"status\" role=\"status\" class=\"auth-status\">");
        WriteEncoded(writer, statusMessage);
        Write(writer, "</p>");
    }

    // The sentence is written around its placeholder, every part encoded, so a format without the placeholder is
    // written as it is.
    private static void WriteConsentPrompt(
        IBufferWriter<char> writer,
        string consentPromptFormat,
        string appName
    )
    {
        var placeholderIndex = consentPromptFormat.IndexOf(
            ConsentPromptPlaceholder,
            StringComparison.Ordinal
        );
        if (placeholderIndex < 0)
        {
            WriteEncoded(writer, consentPromptFormat);
            return;
        }

        var beforePlaceholder = consentPromptFormat.AsSpan(0, placeholderIndex);
        WriteEncoded(writer, beforePlaceholder);
        WriteEncoded(writer, appName);
        var afterPlaceholder = consentPromptFormat.AsSpan(
            placeholderIndex + ConsentPromptPlaceholder.Length
        );
        WriteEncoded(writer, afterPlaceholder);
    }

    /// <summary>
    /// Writes the field that carries the connection a form signs in through: a select when several connections are
    /// offered, a hidden input when one is, and nothing when none is. The select starts with a selected blank option
    /// when the form preselects no connection.
    /// </summary>
    /// <param name="writer">The buffer the field is written to.</param>
    /// <param name="messages">The messages of the page's locale.</param>
    /// <param name="form">The form that carries the offered connections and the preselected one.</param>
    private static void WriteConnectionField(
        IBufferWriter<char> writer,
        InteractiveMessages messages,
        InteractivePageForm form
    )
    {
        var connections = form.Connections;
        if (connections.Count == 0)
        {
            return;
        }

        if (connections.Count == 1)
        {
            Write(writer, "<input type=\"hidden\" name=\"" + ConnectionFieldName + "\" value=\"");
            WriteEncoded(writer, connections[0].Name);
            Write(writer, "\" />");
            return;
        }

        Write(writer, "<p><label for=\"" + ConnectionFieldName + "\">");
        WriteEncoded(writer, messages.ConnectionLabel);
        Write(
            writer,
            "</label><br /><select id=\""
                + ConnectionFieldName
                + "\" name=\""
                + ConnectionFieldName
                + "\">"
        );
        // With none preselected, a selected blank option asks for a choice, so a page without JavaScript never posts a
        // connection the end user did not pick.
        if (string.IsNullOrEmpty(form.SelectedConnection))
        {
            Write(writer, "<option value=\"\" selected></option>");
        }

        foreach (var (name, displayName) in connections)
        {
            Write(writer, "<option value=\"");
            WriteEncoded(writer, name);
            var optionEnd = string.Equals(name, form.SelectedConnection, StringComparison.Ordinal)
                ? "\" selected>"
                : "\">";
            Write(writer, optionEnd);
            WriteEncoded(writer, displayName);
            Write(writer, "</option>");
        }

        Write(writer, "</select></p>");
    }

    /// <summary>
    /// Writes the hidden inputs a form posts: its return URL, its antiforgery token and the language tag of its page.
    /// </summary>
    /// <param name="writer">The buffer the inputs are written to.</param>
    /// <param name="form">The form that carries the return URL and the antiforgery token.</param>
    /// <param name="locale">The language of the page, which the post carries back.</param>
    private static void WriteHiddenFields(
        IBufferWriter<char> writer,
        InteractivePageForm form,
        InteractiveLocale locale
    )
    {
        Write(writer, "<input type=\"hidden\" name=\"" + ReturnUrlFieldName + "\" value=\"");
        WriteEncoded(writer, form.ReturnUrl);
        Write(writer, "\" />");
        WriteTokenFields(writer, form, locale);
    }

    /// <summary>
    /// Writes the hidden inputs of a form that carries no return URL: its antiforgery token and the language tag of its
    /// page.
    /// </summary>
    /// <param name="writer">The buffer the inputs are written to.</param>
    /// <param name="form">The form that carries the antiforgery token.</param>
    /// <param name="locale">The language of the page, which the post carries back.</param>
    private static void WriteTokenFields(
        IBufferWriter<char> writer,
        InteractivePageForm form,
        InteractiveLocale locale
    )
    {
        WriteAntiforgeryField(writer, form);
        Write(writer, "<input type=\"hidden\" name=\"" + UiLocalesFieldName + "\" value=\"");
        WriteEncoded(writer, locale.LanguageTag);
        Write(writer, "\" />");
    }

    /// <summary>
    /// Writes the hidden input that carries a form's antiforgery token.
    /// </summary>
    /// <param name="writer">The buffer the input is written to.</param>
    /// <param name="form">The form whose antiforgery token set the input carries.</param>
    private static void WriteAntiforgeryField(IBufferWriter<char> writer, InteractivePageForm form)
    {
        Write(writer, "<input type=\"hidden\" name=\"");
        WriteEncoded(writer, form.Antiforgery.FormFieldName);
        Write(writer, "\" value=\"");
        WriteEncoded(writer, form.Antiforgery.RequestToken ?? string.Empty);
        Write(writer, "\" />");
    }

    /// <summary>
    /// Writes the bundle's head, which ends inside its <c>#root</c>, so the SPA enhances the form on mount; without the
    /// bundle, a minimal standalone document keeps the form working.
    /// </summary>
    /// <remarks>
    /// Either way the document's base is the surface beneath the request's tenant, so the bundle's relative asset URLs,
    /// its API calls, and the forms' relative actions resolve there whatever path the page itself was served at. The
    /// tenant's branding follows the base, so the bundle finds it in the page it mounts over. The bundle's own markup
    /// carries the nonce and the language tag in place of their placeholders; no rendered value does. A tenant's tab
    /// icon is the page's only icon, written before the bundle's head, which is then written without the family's icon
    /// links. A standalone page that only forwards the browser carries a refresh to its next address.
    /// </remarks>
    /// <param name="writer">The buffer the head is written to.</param>
    /// <param name="frame">The document the page is written into.</param>
    /// <param name="title">The title of the standalone document; the bundle's head carries its own.</param>
    /// <param name="refreshHref">
    /// When not null, the address that the standalone page refreshes to through a meta refresh; the bundle's head
    /// ignores it.
    /// </param>
    // See ADR-1193, ADR-1253, ADR-1256 and ADR-1402.
    private static void WriteHead(
        IBufferWriter<char> writer,
        InteractivePageFrame frame,
        string title,
        string? refreshHref = null
    )
    {
        if (frame.Shell is { } shell)
        {
            WriteShellSegment(writer, shell.Prelude.Span, frame);
            WriteBase(writer, frame.SurfaceBase);
            if (frame.Branding is { } branding)
            {
                WriteBranding(writer, branding);
            }

            if (frame.Branding is { FaviconUri: not null, FaviconUrl: { } faviconUrl })
            {
                var iconLink = HtmlIconLinks.Create(faviconUrl);
                Write(writer, iconLink);
                WriteShellSegment(writer, shell.HeadWithoutIcons.Span, frame);
            }
            else
            {
                WriteShellSegment(writer, shell.Head.Span, frame);
            }

            return;
        }

        Write(writer, StandaloneHeadStart);
        WriteEncoded(writer, frame.Locale.LanguageTag);
        Write(writer, StandaloneHeadAfterLanguage);
        WriteBase(writer, frame.SurfaceBase);
        if (refreshHref is not null)
        {
            Write(writer, "<meta http-equiv=\"refresh\" content=\"0;url=");
            WriteEncoded(writer, refreshHref);
            Write(writer, "\" />");
        }

        if (frame.Branding is { FaviconUri: not null, FaviconUrl: { } standaloneFaviconUrl })
        {
            var standaloneIconLink = HtmlIconLinks.Create(standaloneFaviconUrl);
            Write(writer, standaloneIconLink);
        }

        Write(writer, StandaloneTitleStart);
        WriteEncoded(writer, title);
        Write(writer, StandaloneHeadEnd);
    }

    private static void WriteBase(IBufferWriter<char> writer, string surfaceBase)
    {
        Write(writer, "<base href=\"");
        WriteEncoded(writer, surfaceBase);
        Write(writer, "\" />");
    }

    // The bundle reads this block when it mounts (ADR-1253). The default encoder of JsonSerializerOptions.Web escapes
    // `<`, `>` and `&`, so no value can close the block.
    private static void WriteBranding(IBufferWriter<char> writer, InteractiveBranding branding)
    {
        Write(writer, BrandingStart);
        var brandingJson = JsonSerializer.Serialize(branding, JsonSerializerOptions.Web);
        Write(writer, brandingJson);
        Write(writer, BrandingEnd);
    }

    private static void WriteTail(IBufferWriter<char> writer, InteractivePageFrame frame)
    {
        if (frame.Shell is { } shell)
        {
            WriteShellSegment(writer, shell.Tail.Span, frame);
            return;
        }

        Write(writer, StandaloneTail);
    }

    // Writes a segment of the bundle's own document with the response's nonce in place of every nonce placeholder and
    // the page's language tag in place of every language placeholder, whichever comes first.
    private static void WriteShellSegment(
        IBufferWriter<char> writer,
        ReadOnlySpan<char> segment,
        InteractivePageFrame frame
    )
    {
        while (true)
        {
            var nonceIndex = segment.IndexOf(
                InteractiveBundleShell.NoncePlaceholder,
                StringComparison.Ordinal
            );
            var languageIndex = segment.IndexOf(
                InteractiveBundleShell.LanguagePlaceholder,
                StringComparison.Ordinal
            );
            if (nonceIndex < 0 && languageIndex < 0)
            {
                Write(writer, segment);
                return;
            }

            var isNonceFirst = nonceIndex >= 0 && (languageIndex < 0 || nonceIndex < languageIndex);
            var index = isNonceFirst ? nonceIndex : languageIndex;
            var placeholderLength = isNonceFirst
                ? InteractiveBundleShell.NoncePlaceholder.Length
                : InteractiveBundleShell.LanguagePlaceholder.Length;

            Write(writer, segment[..index]);
            if (isNonceFirst)
            {
                Write(writer, frame.Nonce);
            }
            else
            {
                WriteEncoded(writer, frame.Locale.LanguageTag);
            }

            segment = segment[(index + placeholderLength)..];
        }
    }

    private static void Write(IBufferWriter<char> writer, ReadOnlySpan<char> value) =>
        writer.Write(value);

    /// <summary>
    /// Formats a value in the invariant culture, straight into the buffer. The text isn't encoded, so the format must
    /// yield no character that HTML escapes.
    /// </summary>
    /// <param name="writer">The buffer the text is written to.</param>
    /// <param name="value">The value.</param>
    /// <param name="format">The format of the text, or an empty one for the value's default format.</param>
    /// <typeparam name="TValue">The type of the value.</typeparam>
    /// <exception cref="InvalidOperationException">The text does not fit the buffer's next span.</exception>
    private static void WriteInvariant<TValue>(
        IBufferWriter<char> writer,
        TValue value,
        ReadOnlySpan<char> format
    )
        where TValue : ISpanFormattable
    {
        var destination = writer.GetSpan(MaxInvariantTextLength);
        if (!value.TryFormat(destination, out var written, format, CultureInfo.InvariantCulture))
            throw new InvalidOperationException("The value does not fit its buffer.");

        writer.Advance(written);
    }

    private static void WriteEncoded(IBufferWriter<char> writer, ReadOnlySpan<char> value)
    {
        var encoder = HtmlEncoder.Default;
        var sizeHint = value.Length;
        while (true)
        {
            var buffer = writer.GetSpan(sizeHint);
            var status = encoder.Encode(
                value,
                buffer,
                out var consumed,
                out var written,
                isFinalBlock: true
            );
            writer.Advance(written);
            value = value[consumed..];

            if (status == OperationStatus.Done)
            {
                return;
            }

            // An encoded character can take several characters, so ask for more room than the input still needs.
            sizeHint = Math.Max(sizeHint * 2, 16);
        }
    }
}
