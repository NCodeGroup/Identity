// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using Microsoft.AspNetCore.Antiforgery;
using Xunit;

namespace NCode.Identity.OpenId.Authentication.Interactive.Tests;

public class InteractiveAuthenticationPageRendererTests
{
    private const string BundleShell =
        "<!doctype html><html><head><title>t</title></head><body><div id=\"root\"></div>"
        + "<script src=\"./app.js\"></script></body></html>";

    private const string SurfaceBase = "/acme/account/";

    private const string Nonce = "n0nce";

    private const string NonceBundleShell =
        "<!doctype html><html><head><meta property=\"csp-nonce\" nonce=\"__NCODE_CSP_NONCE__\">"
        + "<script type=\"module\" src=\"./app.js\" nonce=\"__NCODE_CSP_NONCE__\"></script></head>"
        + "<body><div id=\"root\"></div></body></html>";

    private const string LanguageBundleShell =
        "<!doctype html><html lang=\"__NCODE_LANG__\"><head><meta property=\"csp-nonce\" nonce=\"__NCODE_CSP_NONCE__\"></head>"
        + "<body><div id=\"root\"></div></body></html>";

    private static InteractiveBranding AcmeBranding { get; } =
        new("Acme", null, null, null, null, "dark", null);

    private static InteractivePageFrame CreateFrame(
        InteractiveBundleShell? shell = null,
        string surfaceBase = SurfaceBase,
        InteractiveBranding? branding = null,
        InteractiveLocale? locale = null
    ) => new(shell, surfaceBase, branding, Nonce, locale ?? TestLocales.Xx);

    private static InteractivePageForm CreateForm(
        string antiforgeryFieldName,
        string antiforgeryToken
    ) => new(new AntiforgeryTokenSet(antiforgeryToken, null, antiforgeryFieldName, null));

    #region RenderLoginPage Tests

    [Fact]
    public void RenderLoginPage_Always_ContainsStableAutomationIdsAndFields()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderLoginPage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "token-123") with
            {
                ReturnUrl = "/connect/authorize",
            }
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains("id=\"username\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"password\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"login\"", html, StringComparison.Ordinal);
        Assert.Contains("method=\"post\" action=\"login\"", html, StringComparison.Ordinal);
        Assert.Contains(
            "name=\"ReturnUrl\" value=\"/connect/authorize\"",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "name=\"__RequestVerificationToken\" value=\"token-123\"",
            html,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void RenderLoginPage_Always_RendersTheCancelControl()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderLoginPage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "token-123")
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains(
            "<button id=\"login-cancel\" name=\"action\" value=\"cancel\" type=\"submit\" formnovalidate>",
            html,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void RenderLoginPage_WhenErrorMessage_RendersIt()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderLoginPage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "t") with
            {
                ReturnUrl = "/",
                ErrorMessage = "The username or password is incorrect.",
            }
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains("role=\"alert\"", html, StringComparison.Ordinal);
        Assert.Contains("The username or password is incorrect.", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderLoginPage_WhenHostileReturnUrl_EncodesIt()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderLoginPage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "t") with
            {
                ReturnUrl = "\"><script>alert(1)</script>",
            }
        );
        var html = writer.WrittenSpan.ToString();

        Assert.DoesNotContain("<script>alert(1)</script>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderLoginPage_WhenBundlePresent_InjectsFormIntoRoot()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderLoginPage(
            writer,
            CreateFrame(shell: InteractiveBundleShell.TryCreate(BundleShell)),
            CreateForm("__RequestVerificationToken", "t") with
            {
                ReturnUrl = "/",
            }
        );
        var html = writer.WrittenSpan.ToString();

        // The empty mount point is replaced by the form, and the SPA script tag is preserved.
        Assert.DoesNotContain("<div id=\"root\"></div>", html, StringComparison.Ordinal);
        Assert.Contains("<div id=\"root\"><main", html, StringComparison.Ordinal);
        Assert.Contains("<script src=\"./app.js\">", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderLoginPage_WhenBundlePresent_WritesTheFormBetweenTheBundleHeadAndTail()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderLoginPage(
            writer,
            CreateFrame(shell: InteractiveBundleShell.TryCreate(BundleShell)),
            CreateForm("__RequestVerificationToken", "t") with
            {
                ReturnUrl = "/",
            }
        );
        var html = writer.WrittenSpan.ToString();

        // The document's base is written first inside <head>, so it resolves the bundle's relative asset URLs.
        Assert.StartsWith(
            "<!doctype html><html><head><base href=\"/acme/account/\" /><title>t</title></head>"
                + "<body><div id=\"root\"><main",
            html,
            StringComparison.Ordinal
        );
        Assert.EndsWith(
            "</main></div><script src=\"./app.js\"></script></body></html>",
            html,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void RenderLoginPage_WhenTheEncodedValueOutgrowsTheBuffer_EncodesAllOfIt()
    {
        var writer = new ArrayBufferWriter<char>(initialCapacity: 1);
        InteractiveAuthenticationPageRenderer.RenderLoginPage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "t") with
            {
                ReturnUrl = "/",
                ErrorMessage = new string('<', 1000),
            }
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains(
            $"class=\"auth-error\">{string.Concat(Enumerable.Repeat("&lt;", 1000))}</p>",
            html,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void RenderLoginPage_WhenBundlePresent_EmbedsTheBrandingAfterTheBase()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderLoginPage(
            writer,
            CreateFrame(
                shell: InteractiveBundleShell.TryCreate(BundleShell),
                branding: AcmeBranding
            ),
            CreateForm("__RequestVerificationToken", "t") with
            {
                ReturnUrl = "/",
            }
        );
        var html = writer.WrittenSpan.ToString();

        Assert.StartsWith(
            "<!doctype html><html><head><base href=\"/acme/account/\" />"
                + "<script type=\"application/json\" id=\"branding\">{\"displayName\":\"Acme\",\"mode\":\"dark\"}</script>"
                + "<title>t</title></head>",
            html,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void RenderLoginPage_WhenTheBrandingHoldsMarkup_EscapesItInsideTheDataBlock()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderLoginPage(
            writer,
            CreateFrame(
                shell: InteractiveBundleShell.TryCreate(BundleShell),
                branding: new InteractiveBranding(
                    "</script><script>alert(1)</script>",
                    null,
                    null,
                    null,
                    null,
                    null,
                    null
                )
            ),
            CreateForm("__RequestVerificationToken", "t") with
            {
                ReturnUrl = "/",
            }
        );
        var html = writer.WrittenSpan.ToString();

        Assert.DoesNotContain("</script><script>alert(1)", html, StringComparison.Ordinal);
        Assert.Contains("\\u003C/script\\u003E", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderLoginPage_WhenBundleIsAbsent_EmbedsNoBranding()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderLoginPage(
            writer,
            CreateFrame(branding: AcmeBranding),
            CreateForm("__RequestVerificationToken", "t") with
            {
                ReturnUrl = "/",
            }
        );
        var html = writer.WrittenSpan.ToString();

        Assert.DoesNotContain("id=\"branding\"", html, StringComparison.Ordinal);
    }

    private const string IconBundleShell =
        "<!doctype html><html><head><link rel=\"icon\" href=\"./assets/favicon-ab12.ico\" sizes=\"32x32\">"
        + "<link rel=\"apple-touch-icon\" href=\"./assets/apple-touch-icon-ab12.png\"><title>t</title></head>"
        + "<body><div id=\"root\"></div></body></html>";

    private static string RenderLoginPageHtml(InteractiveBundleShell? shell, string? faviconUrl)
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderLoginPage(
            writer,
            CreateFrame(
                shell: shell,
                branding: new InteractiveBranding("Acme", null, faviconUrl, null, null, null, null)
            ),
            CreateForm("__RequestVerificationToken", "t") with
            {
                ReturnUrl = "/",
            }
        );
        return writer.WrittenSpan.ToString();
    }

    [Fact]
    public void RenderLoginPage_WhenTheTenantSetsAFavicon_LinksItInPlaceOfTheFamilysIcons()
    {
        var html = RenderLoginPageHtml(
            InteractiveBundleShell.TryCreate(IconBundleShell),
            "https://cdn.acme.example/tab.ico"
        );

        Assert.Contains(
            "<link rel=\"icon\" href=\"https://cdn.acme.example/tab.ico\" />",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains("<title>t</title>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("favicon-ab12", html, StringComparison.Ordinal);
        Assert.DoesNotContain("apple-touch-icon", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderLoginPage_WhenTheTenantSetsNoFavicon_KeepsTheFamilysIcons()
    {
        var html = RenderLoginPageHtml(InteractiveBundleShell.TryCreate(IconBundleShell), null);

        Assert.Contains("favicon-ab12", html, StringComparison.Ordinal);
        Assert.Contains("apple-touch-icon", html, StringComparison.Ordinal);
        Assert.DoesNotContain("cdn.acme.example", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderLoginPage_WhenTheFaviconIsNotHttps_KeepsTheFamilysIcons()
    {
        var html = RenderLoginPageHtml(
            InteractiveBundleShell.TryCreate(IconBundleShell),
            "http://cdn.acme.example/tab.ico"
        );

        Assert.Contains("favicon-ab12", html, StringComparison.Ordinal);
        Assert.Contains("apple-touch-icon", html, StringComparison.Ordinal);
        Assert.DoesNotContain("cdn.acme.example", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderLoginPage_WhenBundleIsAbsentAndTheTenantSetsAFavicon_LinksItOnce()
    {
        var html = RenderLoginPageHtml(null, "https://cdn.acme.example/tab.ico");

        Assert.Equal(1, CountOccurrences(html, "<link rel=\"icon\""));
        Assert.Contains(
            "<link rel=\"icon\" href=\"https://cdn.acme.example/tab.ico\" />",
            html,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void RenderLoginPage_WhenTheTenantSetsAFavicon_WritesTheConfiguredTextAsTheHref()
    {
        var html = RenderLoginPageHtml(null, "https://CDN.acme.example");

        Assert.Contains(
            "<link rel=\"icon\" href=\"https://CDN.acme.example\" />",
            html,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void RenderLoginPage_WhenBundleIsAbsentAndTheTenantSetsNoFavicon_LinksNoIcon()
    {
        var html = RenderLoginPageHtml(null, null);

        Assert.DoesNotContain("<link", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderLoginPage_WithAForgotPasswordHref_WritesTheLink()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderLoginPage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "t") with
            {
                ReturnUrl = "/",
                ForgotPasswordHref = "password/forgot?ReturnUrl=%2F&a=\"b\"",
            }
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains(
            "<p><a id=\"forgot-password-link\" href=\"password/forgot?ReturnUrl=%2F&amp;a=&quot;b&quot;\">Xx forgot link</a></p>",
            html,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void RenderLoginPage_WithoutAForgotPasswordHref_WritesNoLink()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderLoginPage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "t") with
            {
                ReturnUrl = "/",
            }
        );
        var html = writer.WrittenSpan.ToString();

        Assert.DoesNotContain("forgot-password-link", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderLoginPage_WithAStatusMessage_WritesItAsAStatus()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderLoginPage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "t") with
            {
                ReturnUrl = "/",
                StatusMessage = "Done <b>",
            }
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains(
            "<p id=\"status\" role=\"status\" class=\"auth-status\">Done &lt;b&gt;</p>",
            html,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void RenderLoginPage_WithSeveralConnections_WritesASelectWithThePreselectedOption()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderLoginPage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "t") with
            {
                ReturnUrl = "/",
                Connections = [("local", "Username and password"), ("staff", "Staff <b>")],
                SelectedConnection = "staff",
            }
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains(
            "<label for=\"connection\">Xx connection</label>",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "<select id=\"connection\" name=\"connection\">",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "<option value=\"local\">Username and password</option>",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "<option value=\"staff\" selected>Staff &lt;b&gt;</option>",
            html,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain("<option value=\"\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderLoginPage_WithSeveralConnectionsAndNonePreselected_WritesASelectedBlankFirstOption()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderLoginPage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "t") with
            {
                ReturnUrl = "/",
                Connections = [("local", "Username and password"), ("staff", "Staff")],
                SelectedConnection = null,
            }
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains(
            "<select id=\"connection\" name=\"connection\"><option value=\"\" selected></option><option value=\"local\">",
            html,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain("\" selected>Username", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderForgotPasswordPage_WithSeveralConnectionsAndNonePreselected_WritesASelectedBlankFirstOption()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderForgotPasswordPage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "t") with
            {
                ReturnUrl = "/",
                Connections = [("local", "Username and password"), ("staff", "Staff")],
                SelectedConnection = null,
            }
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains(
            "<select id=\"connection\" name=\"connection\"><option value=\"\" selected></option><option value=\"local\">",
            html,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void RenderLoginPage_WithOneConnection_WritesAHiddenInput()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderLoginPage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "t") with
            {
                ReturnUrl = "/",
                Connections = [("local", "Username and password")],
                SelectedConnection = "local",
            }
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains(
            "<input type=\"hidden\" name=\"connection\" value=\"local\" />",
            html,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain("<select", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderLoginPage_WithNoConnection_WritesNoConnectionField()
    {
        var html = RenderLoginPageHtml(null, null);

        Assert.DoesNotContain("name=\"connection\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderForgotPasswordPage_WithSeveralConnections_WritesASelect()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderForgotPasswordPage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "t") with
            {
                ReturnUrl = "/",
                Connections = [("local", "Username and password"), ("staff", "Staff")],
                SelectedConnection = "local",
            }
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains(
            "<option value=\"local\" selected>Username and password</option>",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains("<option value=\"staff\">Staff</option>", html, StringComparison.Ordinal);
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }

    [Fact]
    public void RenderLoginPage_WhenRedirectConnectionsAreOffered_WritesAButtonFormForEachInOrder()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderLoginPage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "token-123") with
            {
                ReturnUrl = "/connect/authorize",
                RedirectConnections = [("corp", "Corp"), ("partner", "Partner")],
            }
        );
        var html = writer.WrittenSpan.ToString();

        const string corpForm =
            "<form method=\"post\" action=\"/acme/account/connections/corp/start\">";
        const string partnerForm =
            "<form method=\"post\" action=\"/acme/account/connections/partner/start\">";
        const string tokenField = "name=\"__RequestVerificationToken\" value=\"token-123\"";
        var loginIndex = html.IndexOf("id=\"login\"", StringComparison.Ordinal);
        var corpIndex = html.IndexOf(corpForm, StringComparison.Ordinal);
        var partnerIndex = html.IndexOf(partnerForm, StringComparison.Ordinal);
        var tokenCount = CountOccurrences(html, tokenField);
        Assert.True(corpIndex > loginIndex);
        Assert.True(partnerIndex > corpIndex);
        Assert.Contains(
            "<button id=\"connection-corp\" type=\"submit\">Corp</button>",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "<button id=\"connection-partner\" type=\"submit\">Partner</button>",
            html,
            StringComparison.Ordinal
        );
        Assert.Equal(3, tokenCount);
    }

    [Fact]
    public void RenderLoginPage_WhenARedirectConnectionsDisplayNameHasMarkup_EncodesIt()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderLoginPage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "token-123") with
            {
                RedirectConnections = [("corp", "<b>Corp & Co</b>")],
            }
        );
        var html = writer.WrittenSpan.ToString();

        Assert.DoesNotContain("<b>Corp", html, StringComparison.Ordinal);
        Assert.Contains("&lt;b&gt;Corp &amp; Co&lt;/b&gt;", html, StringComparison.Ordinal);
    }

    #endregion

    #region RenderConsentPage Tests

    [Fact]
    public void RenderConsentPage_Always_ContainsStableAllowAndDenyIds()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderConsentPage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "t") with
            {
                ReturnUrl = "/continue",
            },
            appName: "Conformance Client",
            scopes: []
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains("id=\"consent-allow\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"consent-deny\"", html, StringComparison.Ordinal);
        Assert.Contains("method=\"post\" action=\"consent\"", html, StringComparison.Ordinal);
        Assert.Contains("Conformance Client", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderConsentPage_WhenScopes_RendersACheckboxPerScopeWithCheckedState()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderConsentPage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "t") with
            {
                ReturnUrl = "/continue",
            },
            appName: "App",
            scopes:
            [
                new InteractiveAuthenticationPageRenderer.ScopeView("openid", "Sign you in", true),
                new InteractiveAuthenticationPageRenderer.ScopeView("email", null, false),
            ]
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains(
            "type=\"checkbox\" name=\"scope\" value=\"openid\" checked",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains("Sign you in", html, StringComparison.Ordinal);
        Assert.Contains(
            "type=\"checkbox\" name=\"scope\" value=\"email\" />",
            html,
            StringComparison.Ordinal
        );
    }

    #endregion

    #region RenderLogoutConfirmationPage Tests

    [Fact]
    public void RenderLogoutConfirmationPage_Always_ContainsStableConfirmAndCancelIds()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderLogoutConfirmationPage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "t") with
            {
                ReturnUrl = "/continue",
            }
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains("id=\"logout-confirm\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"logout-cancel\"", html, StringComparison.Ordinal);
        Assert.Contains(
            "method=\"post\" action=\"logout/confirm\"",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains("value=\"logout\"", html, StringComparison.Ordinal);
        Assert.Contains("value=\"cancel\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderLogoutConfirmationPage_WhenHostileReturnUrl_EncodesIt()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderLogoutConfirmationPage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "t") with
            {
                ReturnUrl = "\"><script>alert(1)</script>",
            }
        );
        var html = writer.WrittenSpan.ToString();

        Assert.DoesNotContain("<script>alert(1)</script>", html, StringComparison.Ordinal);
    }

    #endregion

    #region RenderErrorPage Tests

    [Fact]
    public void RenderErrorPage_Always_ContainsStableAutomationElementAndErrorCode()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderErrorPage(
            writer,
            CreateFrame(),
            errorCode: "unauthorized_client",
            errorDescription: "The specified 'redirect_uri' is not valid for the associated 'client_id'."
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains("id=\"authorization-error\"", html, StringComparison.Ordinal);
        Assert.Contains("role=\"alert\"", html, StringComparison.Ordinal);
        Assert.Contains("data-error-code=\"unauthorized_client\"", html, StringComparison.Ordinal);
        Assert.Contains("unauthorized_client", html, StringComparison.Ordinal);
        Assert.Contains(
            "The specified &#x27;redirect_uri&#x27; is not valid for the associated &#x27;client_id&#x27;.",
            html,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void RenderErrorPage_WhenNoDescription_OmitsDescriptionElement()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderErrorPage(
            writer,
            CreateFrame(),
            errorCode: "invalid_client",
            errorDescription: null
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains("id=\"authorization-error\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "id=\"authorization-error-description\"",
            html,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void RenderErrorPage_WhenHostileErrorCode_EncodesIt()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderErrorPage(
            writer,
            CreateFrame(),
            errorCode: "\"><script>alert(1)</script>",
            errorDescription: null
        );
        var html = writer.WrittenSpan.ToString();

        Assert.DoesNotContain("<script>alert(1)</script>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderErrorPage_WhenBundlePresent_InjectsErrorIntoRoot()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderErrorPage(
            writer,
            CreateFrame(shell: InteractiveBundleShell.TryCreate(BundleShell)),
            errorCode: "invalid_client",
            errorDescription: null
        );
        var html = writer.WrittenSpan.ToString();

        Assert.DoesNotContain("<div id=\"root\"></div>", html, StringComparison.Ordinal);
        Assert.Contains("<div id=\"root\"><main", html, StringComparison.Ordinal);
        Assert.Contains("<script src=\"./app.js\">", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderErrorPage_WhenBundleIsAbsent_WritesTheSurfaceBase()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderErrorPage(
            writer,
            CreateFrame(surfaceBase: "/a&b/account/"),
            errorCode: "invalid_client",
            errorDescription: null
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains(
            "<head><meta charset=\"utf-8\" /><base href=\"/a&amp;b/account/\" />",
            html,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void RenderErrorPage_WhenTheDescriptionCarriesTheNoncePlaceholder_WritesItAsText()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderErrorPage(
            writer,
            CreateFrame(shell: InteractiveBundleShell.TryCreate(NonceBundleShell)),
            errorCode: "invalid_client",
            errorDescription: "__NCODE_CSP_NONCE__"
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains(
            "class=\"auth-error-description\">__NCODE_CSP_NONCE__</p>",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains("nonce=\"n0nce\"", html, StringComparison.Ordinal);
    }

    #endregion

    #region RenderTooManyRequestsPage Tests

    [Fact]
    public void RenderTooManyRequestsPage_WithoutTheBundle_WritesAStandalonePageWithTheRateLimitedAlert()
    {
        var writer = new ArrayBufferWriter<char>();

        InteractiveAuthenticationPageRenderer.RenderTooManyRequestsPage(writer, CreateFrame());

        var html = writer.WrittenSpan.ToString();
        Assert.Equal(
            "<!doctype html><html lang=\"xx\"><head><meta charset=\"utf-8\" />"
                + "<base href=\"/acme/account/\" />"
                + "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\" />"
                + "<title>Xx too many requests title</title></head><body><div id=\"root\">"
                + "<main class=\"auth-card\"><h1>Xx too many requests title</h1>"
                + "<p id=\"rate-limited\" role=\"alert\" class=\"auth-error\">Xx too many requests message</p>"
                + "</main></div></body></html>",
            html
        );
    }

    [Fact]
    public void RenderTooManyRequestsPage_WhenAMessageHoldsMarkup_EncodesIt()
    {
        var locale = TestLocales.Xx with
        {
            Messages = TestLocales.Xx.Messages with
            {
                TooManyRequestsMessage = "<script>alert(1)</script>",
            },
        };
        var writer = new ArrayBufferWriter<char>();

        InteractiveAuthenticationPageRenderer.RenderTooManyRequestsPage(
            writer,
            CreateFrame(locale: locale)
        );

        var html = writer.WrittenSpan.ToString();
        Assert.DoesNotContain("<script>alert(1)</script>", html, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html, StringComparison.Ordinal);
    }

    #endregion

    #region RenderSelfPostPage Tests

    [Fact]
    public void RenderSelfPostPage_WhenRendered_PostsToTheAction()
    {
        var writer = new ArrayBufferWriter<char>();
        List<KeyValuePair<string, string>> fields = [KeyValuePair.Create("state", "s1")];

        InteractiveAuthenticationPageRenderer.RenderSelfPostPage(
            writer,
            CreateFrame(),
            "/acme/account/connections/corp/callback",
            fields
        );

        Assert.Equal(
            "<!doctype html><html lang=\"xx\"><head><meta charset=\"utf-8\" />"
                + "<base href=\"/acme/account/\" />"
                + "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\" />"
                + "<title>Xx sign-in title</title></head><body><div id=\"root\">"
                + "<main class=\"auth-card\"><form id=\"redirect-sign-in-continue\" method=\"post\" "
                + "action=\"/acme/account/connections/corp/callback\">"
                + "<input type=\"hidden\" name=\"state\" value=\"s1\" />"
                + "<noscript><p>Xx connection continue prompt</p><button type=\"submit\">Xx connection continue button</button></noscript>"
                + "</form><script>document.forms[0].submit();</script></main></div></body></html>",
            writer.WrittenSpan.ToString()
        );
    }

    [Fact]
    public void RenderSelfPostPage_WhenRendered_EncodesEachField()
    {
        var writer = new ArrayBufferWriter<char>();
        List<KeyValuePair<string, string>> fields =
        [
            KeyValuePair.Create("state", "a&b\"c"),
            KeyValuePair.Create("code", "<x>"),
        ];

        InteractiveAuthenticationPageRenderer.RenderSelfPostPage(
            writer,
            CreateFrame(),
            "/acme/account/connections/corp/callback",
            fields
        );

        var html = writer.WrittenSpan.ToString();
        Assert.Contains(
            "<input type=\"hidden\" name=\"state\" value=\"a&amp;b&quot;c\" />",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "<input type=\"hidden\" name=\"code\" value=\"&lt;x&gt;\" />",
            html,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain("<x>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderSelfPostPage_WhenTheFrameHasTheBundle_Throws()
    {
        var writer = new ArrayBufferWriter<char>();
        var frame = CreateFrame(shell: InteractiveBundleShell.TryCreate(BundleShell));

        var exception = Assert.Throws<ArgumentException>(() =>
            InteractiveAuthenticationPageRenderer.RenderSelfPostPage(
                writer,
                frame,
                "/acme/account/connections/corp/callback",
                []
            )
        );

        Assert.Equal("frame", exception.ParamName);
        Assert.Equal(0, writer.WrittenCount);
    }

    #endregion

    #region RenderRefreshPage Tests

    [Fact]
    public void RenderRefreshPage_WhenRendered_RefreshesToTheHref()
    {
        var writer = new ArrayBufferWriter<char>();

        InteractiveAuthenticationPageRenderer.RenderRefreshPage(
            writer,
            CreateFrame(),
            "/acme/account/login/code?a=1&b=2"
        );

        Assert.Equal(
            "<!doctype html><html lang=\"xx\"><head><meta charset=\"utf-8\" />"
                + "<base href=\"/acme/account/\" />"
                + "<meta http-equiv=\"refresh\" content=\"0;url=/acme/account/login/code?a=1&amp;b=2\" />"
                + "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\" />"
                + "<title>Xx sign-in title</title></head><body><div id=\"root\">"
                + "<main class=\"auth-card\"><p><a id=\"redirect-sign-in-continue\" "
                + "href=\"/acme/account/login/code?a=1&amp;b=2\">Xx connection continue prompt</a></p></main>"
                + "</div></body></html>",
            writer.WrittenSpan.ToString()
        );
    }

    [Fact]
    public void RenderRefreshPage_WhenTheFrameHasTheBundle_Throws()
    {
        var writer = new ArrayBufferWriter<char>();
        var frame = CreateFrame(shell: InteractiveBundleShell.TryCreate(BundleShell));

        var exception = Assert.Throws<ArgumentException>(() =>
            InteractiveAuthenticationPageRenderer.RenderRefreshPage(
                writer,
                frame,
                "/acme/account/login/code"
            )
        );

        Assert.Equal("frame", exception.ParamName);
        Assert.Equal(0, writer.WrittenCount);
    }

    #endregion

    #region RenderBundlePage Tests

    [Fact]
    public void RenderBundlePage_Always_WritesTheBundleWithItsBaseAndAnEmptyMountPoint()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderBundlePage(
            writer,
            CreateFrame(shell: InteractiveBundleShell.TryCreate(BundleShell))
        );

        Assert.Equal(
            "<!doctype html><html><head><base href=\"/acme/account/\" /><title>t</title></head><body>"
                + "<div id=\"root\"></div><script src=\"./app.js\"></script></body></html>",
            writer.WrittenSpan.ToString()
        );
    }

    [Fact]
    public void RenderBundlePage_WhenTheFrameHasNoBundle_Throws()
    {
        var writer = new ArrayBufferWriter<char>();

        var exception = Assert.Throws<ArgumentException>(() =>
            InteractiveAuthenticationPageRenderer.RenderBundlePage(writer, CreateFrame())
        );

        Assert.Equal("frame", exception.ParamName);
        Assert.Equal(0, writer.WrittenCount);
    }

    [Fact]
    public void RenderBundlePage_WhenBrandingIsGiven_EmbedsItAfterTheBase()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderBundlePage(
            writer,
            CreateFrame(
                shell: InteractiveBundleShell.TryCreate(BundleShell),
                branding: AcmeBranding
            )
        );

        Assert.Equal(
            "<!doctype html><html><head><base href=\"/acme/account/\" />"
                + "<script type=\"application/json\" id=\"branding\">{\"displayName\":\"Acme\",\"mode\":\"dark\"}</script>"
                + "<title>t</title></head><body><div id=\"root\"></div><script src=\"./app.js\"></script></body></html>",
            writer.WrittenSpan.ToString()
        );
    }

    [Fact]
    public void RenderBundlePage_WhenTheBundleCarriesTheNoncePlaceholder_WritesTheNonceInItsPlace()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderBundlePage(
            writer,
            CreateFrame(shell: InteractiveBundleShell.TryCreate(NonceBundleShell))
        );

        Assert.Equal(
            "<!doctype html><html><head><base href=\"/acme/account/\" />"
                + "<meta property=\"csp-nonce\" nonce=\"n0nce\">"
                + "<script type=\"module\" src=\"./app.js\" nonce=\"n0nce\"></script></head>"
                + "<body><div id=\"root\"></div></body></html>",
            writer.WrittenSpan.ToString()
        );
    }

    #endregion

    #region RenderForgotPasswordPage Tests

    [Fact]
    public void RenderForgotPasswordPage_Always_PostsTheUsernameToTheForgotPasswordEndpoint()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderForgotPasswordPage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "token-123") with
            {
                ReturnUrl = "/continue",
                ErrorMessage = "Xx problem",
            }
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains(
            "method=\"post\" action=\"password/forgot\"",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains("<h1>Xx forgot title</h1>", html, StringComparison.Ordinal);
        Assert.Contains("<p>Xx forgot prompt</p>", html, StringComparison.Ordinal);
        Assert.Contains(
            "id=\"username\" name=\"username\" type=\"text\" autocomplete=\"username\" autofocus required",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains("id=\"send-code\"", html, StringComparison.Ordinal);
        Assert.Contains(">Xx send code</button>", html, StringComparison.Ordinal);
        Assert.Contains("role=\"alert\"", html, StringComparison.Ordinal);
        Assert.Contains("Xx problem", html, StringComparison.Ordinal);
        Assert.Contains("name=\"ReturnUrl\" value=\"/continue\"", html, StringComparison.Ordinal);
        Assert.Contains(
            "name=\"__RequestVerificationToken\" value=\"token-123\"",
            html,
            StringComparison.Ordinal
        );
    }

    #endregion

    #region RenderResetPasswordPage Tests

    [Fact]
    public void RenderResetPasswordPage_Always_CarriesTheFlowAndAsksForTheCodeAndTheNewPassword()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderResetPasswordPage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "token-123") with
            {
                ReturnUrl = "/continue",
            },
            flowId: "flow-123"
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains(
            "method=\"post\" action=\"password/reset\"",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains("<h1>Xx reset title</h1>", html, StringComparison.Ordinal);
        Assert.Contains("name=\"flow\" value=\"flow-123\"", html, StringComparison.Ordinal);
        Assert.Contains(
            "id=\"code\" name=\"code\" type=\"text\" inputmode=\"numeric\" autocomplete=\"one-time-code\" pattern=\"[0-9]{6}\" maxlength=\"6\"",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "id=\"new_password\" name=\"new_password\" type=\"password\" autocomplete=\"new-password\" required",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "id=\"confirm_password\" name=\"confirm_password\" type=\"password\" autocomplete=\"new-password\" required",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains("id=\"reset-password\"", html, StringComparison.Ordinal);
        Assert.Contains(">Xx reset button</button>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("role=\"alert\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderResetPasswordPage_Always_EncodesTheFlow()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderResetPasswordPage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "t") with
            {
                ReturnUrl = "/",
            },
            flowId: "\"><script>alert(1)</script>"
        );
        var html = writer.WrittenSpan.ToString();

        Assert.DoesNotContain("<script>alert(1)</script>", html, StringComparison.Ordinal);
        Assert.Contains("name=\"flow\" value=\"&quot;&gt;", html, StringComparison.Ordinal);
    }

    #endregion

    #region RenderSignInCodePage Tests

    [Fact]
    public void RenderSignInCodePage_DeliveredCode_OffersVerifyAndResend()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderSignInCodePage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "token-123") with
            {
                ErrorMessage = "Xx problem",
                StatusMessage = "Xx sent",
            },
            new InteractiveSignInCodeView { IsDelivered = true, OffersOtherKinds = false }
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains("method=\"post\" action=\"login/code\"", html, StringComparison.Ordinal);
        Assert.Contains("<h1>Xx sign-in code title</h1>", html, StringComparison.Ordinal);
        Assert.Contains("<p>Xx sign-in code prompt</p>", html, StringComparison.Ordinal);
        Assert.Contains("id=\"code\" name=\"code\"", html, StringComparison.Ordinal);
        Assert.Contains(
            "id=\"verify\" name=\"action\" value=\"verify\"",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains(">Xx verify</button>", html, StringComparison.Ordinal);
        Assert.Contains(
            "id=\"resend\" name=\"action\" value=\"resend\" type=\"submit\" formnovalidate",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains(">Xx resend</button>", html, StringComparison.Ordinal);
        Assert.Contains("role=\"alert\"", html, StringComparison.Ordinal);
        Assert.Contains("role=\"status\"", html, StringComparison.Ordinal);
        Assert.Contains(
            "name=\"__RequestVerificationToken\" value=\"token-123\"",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains("name=\"ui_locales\" value=\"xx\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("ReturnUrl", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderSignInCodePage_TypedCode_OffersNoResendAndNoPattern()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderSignInCodePage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "token-123"),
            new InteractiveSignInCodeView { IsDelivered = false, OffersOtherKinds = false }
        );
        var html = writer.WrittenSpan.ToString();

        Assert.DoesNotContain("id=\"resend\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("pattern=", html, StringComparison.Ordinal);
        Assert.Contains(
            $"<h1>{TestLocales.Xx.Messages.SecondFactorTitle}</h1>",
            html,
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void RenderSignInCodePage_OtherKinds_LinksTheChooser()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderSignInCodePage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "token-123"),
            new InteractiveSignInCodeView { IsDelivered = true, OffersOtherKinds = true }
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains("id=\"other-kinds\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderSignInCodePage_ScriptOptions_WritesThemAndThePasskeyPrompt()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderSignInCodePage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "token-123"),
            new InteractiveSignInCodeView
            {
                IsDelivered = false,
                OffersOtherKinds = true,
                Kind = SecondFactorKinds.Passkey,
                ScriptOptions = "{\"challenge\":\"a<b\"}",
            }
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains("data-second-factor-kind=\"passkey\"", html, StringComparison.Ordinal);
        Assert.Contains(
            "data-webauthn-options=\"{&quot;challenge&quot;:&quot;a&lt;b&quot;}\"",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains("id=\"webauthn-options\"", html, StringComparison.Ordinal);
        Assert.Contains("id=\"passkey-requires-script\"", html, StringComparison.Ordinal);
        Assert.Contains(
            "id=\"code\" name=\"code\" type=\"hidden\"",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "<button id=\"verify\" type=\"submit\" disabled>",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains("id=\"other-kinds\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderSignInCodePage_RecoveryCode_AsksForARecoveryCode()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderSignInCodePage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "token-123"),
            new InteractiveSignInCodeView
            {
                IsDelivered = false,
                OffersOtherKinds = false,
                Kind = SecondFactorKinds.RecoveryCode,
            }
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains(
            "data-second-factor-kind=\"recovery_code\"",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains(
            $"<p>{TestLocales.Xx.Messages.RecoveryCodePrompt}</p>",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains("autocomplete=\"off\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("inputmode=", html, StringComparison.Ordinal);
        Assert.DoesNotContain("pattern=", html, StringComparison.Ordinal);
    }

    #endregion

    #region RenderSecondFactorChooserPage Tests

    [Fact]
    public void RenderSecondFactorChooserPage_Options_ShowEachDisplayNameAndKind()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderSecondFactorChooserPage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "token-123"),
            [new InteractiveSecondFactorOption { Kind = "custom", DisplayName = "Custom <label>" }]
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains(
            "value=\"custom\">Custom &lt;label&gt;</button>",
            html,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain("Custom <label>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderSecondFactorChooserPage_KindThatRequiresScript_HidesItsButton()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderSecondFactorChooserPage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "token-123"),
            [
                new InteractiveSecondFactorOption
                {
                    Kind = "passkey",
                    DisplayName = "Passkey",
                    RequiresScript = true,
                },
                new InteractiveSecondFactorOption { Kind = "totp", DisplayName = "Authenticator" },
            ]
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains("<p hidden><button name=\"kind\"", html, StringComparison.Ordinal);
        Assert.Contains("value=\"passkey\">Passkey</button>", html, StringComparison.Ordinal);
        Assert.Contains("<p><button name=\"kind\"", html, StringComparison.Ordinal);
    }

    #endregion

    #region Form Action Tests

    // A page's <base href> names the surface, so a relative form action resolves against BasePath.
    [Theory]
    [InlineData(
        InteractiveAuthenticationPageRenderer.ForgotPasswordFormAction,
        InteractiveAuthenticationDefaults.PasswordForgotPath
    )]
    [InlineData(
        InteractiveAuthenticationPageRenderer.ResetPasswordFormAction,
        InteractiveAuthenticationDefaults.PasswordResetPath
    )]
    [InlineData(
        InteractiveAuthenticationPageRenderer.SignInCodeFormAction,
        InteractiveAuthenticationDefaults.LoginCodePath
    )]
    public void FormAction_Always_ResolvesAgainstTheBaseToItsRoute(string formAction, string route)
    {
        var baseUri = new Uri(
            "https://op.example" + InteractiveAuthenticationDefaults.BasePath + "/"
        );

        var resolved = new Uri(baseUri, formAction);

        Assert.Equal(route, resolved.AbsolutePath);
    }

    #endregion

    #region Locale Tests

    [Fact]
    public void RenderLoginPage_WhenStandalone_WritesTheLocaleIntoTheDocumentAndTheForm()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderLoginPage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "t") with
            {
                ReturnUrl = "/",
                ErrorMessage = TestLocales.Xx.Messages.InvalidCredentialsError,
            }
        );
        var html = writer.WrittenSpan.ToString();

        Assert.StartsWith(
            "<!doctype html><html lang=\"xx\"><head>",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains("<title>Xx sign-in title</title>", html, StringComparison.Ordinal);
        Assert.Contains("<h1>Xx sign-in title</h1>", html, StringComparison.Ordinal);
        Assert.Contains(
            "<label for=\"username\">Xx username</label>",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "<label for=\"password\">Xx password</label>",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains(">Xx sign-in button</button>", html, StringComparison.Ordinal);
        Assert.Contains("Xx invalid credentials", html, StringComparison.Ordinal);
        Assert.Contains("name=\"ui_locales\" value=\"xx\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Sign in", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderLoginPage_WhenTheShellCarriesTheLanguagePlaceholder_WritesTheLocaleInItsPlace()
    {
        var shell = InteractiveBundleShell.TryCreate(LanguageBundleShell);
        Assert.NotNull(shell);
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderLoginPage(
            writer,
            CreateFrame(shell: shell),
            CreateForm("__RequestVerificationToken", "t") with
            {
                ReturnUrl = "/",
            }
        );
        var html = writer.WrittenSpan.ToString();

        Assert.StartsWith(
            "<!doctype html><html lang=\"xx\"><head>",
            html,
            StringComparison.Ordinal
        );
        Assert.Contains("nonce=\"n0nce\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain(
            InteractiveBundleShell.LanguagePlaceholder,
            html,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain(
            InteractiveBundleShell.NoncePlaceholder,
            html,
            StringComparison.Ordinal
        );
        Assert.Contains("<h1>Xx sign-in title</h1>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderConsentPage_Always_PlacesTheEncodedApplicationNameInTheLocalesPrompt()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderConsentPage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "t") with
            {
                ReturnUrl = "/",
            },
            appName: "<Acme>",
            scopes: []
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains("<h1>Xx authorize title</h1>", html, StringComparison.Ordinal);
        Assert.Contains("<p>&lt;Acme&gt; xx consent prompt:</p>", html, StringComparison.Ordinal);
        Assert.Contains(">Xx deny</button>", html, StringComparison.Ordinal);
        Assert.Contains(">Xx allow</button>", html, StringComparison.Ordinal);
        Assert.Contains("name=\"ui_locales\" value=\"xx\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderConsentPage_WhenTheFormatHasNoPlaceholder_WritesItAsItIs()
    {
        var locale = TestLocales.Xx with
        {
            Messages = TestLocales.Xx.Messages with
            {
                ConsentPromptFormat = "Choose what to allow:",
            },
        };
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderConsentPage(
            writer,
            CreateFrame(locale: locale),
            CreateForm("__RequestVerificationToken", "t") with
            {
                ReturnUrl = "/",
            },
            appName: "Acme",
            scopes: []
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains("<p>Choose what to allow:</p>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Acme", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderLogoutConfirmationPage_Always_WritesTheLocalesText()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderLogoutConfirmationPage(
            writer,
            CreateFrame(),
            CreateForm("__RequestVerificationToken", "t") with
            {
                ReturnUrl = "/",
            }
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains("<html lang=\"xx\">", html, StringComparison.Ordinal);
        Assert.Contains("<h1>Xx sign-out titl&#xE9;</h1>", html, StringComparison.Ordinal);
        Assert.Contains("Xx sign-out question?", html, StringComparison.Ordinal);
        Assert.Contains(">Xx stay sign&#xE9;d in</button>", html, StringComparison.Ordinal);
        Assert.Contains(">Xx sign-out button</button>", html, StringComparison.Ordinal);
        Assert.Contains("name=\"ui_locales\" value=\"xx\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderErrorPage_Always_WritesTheLocalesTitle()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderErrorPage(
            writer,
            CreateFrame(),
            errorCode: "invalid_client",
            errorDescription: null
        );
        var html = writer.WrittenSpan.ToString();

        Assert.Contains("<html lang=\"xx\">", html, StringComparison.Ordinal);
        Assert.Contains("<title>Xx error title</title>", html, StringComparison.Ordinal);
        Assert.Contains("<h1>Xx error title</h1>", html, StringComparison.Ordinal);
    }

    #endregion
}
