// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Buffers;
using Microsoft.AspNetCore.Antiforgery;
using NCode.Buffers;
using Xunit;

namespace NCode.Identity.OpenId.Authentication.Interactive.Tests;

public sealed class InteractiveSecurityPageRendererTests
{
    private const string TokenField = "name=\"__RequestVerificationToken\" value=\"token-1\"";
    private const string LocaleField = "name=\"ui_locales\" value=\"xx\"";

    private static InteractivePageFrame Frame { get; } =
        new(Shell: null, "/acme/account/", Branding: null, "n0nce", TestLocales.Xx);

    private static InteractivePageForm Form { get; } =
        new(new AntiforgeryTokenSet("token-1", null, "__RequestVerificationToken", null));

    private static InteractiveSecondFactorOption TotpOption { get; } =
        new() { Kind = "totp", DisplayName = "Authenticator <app>" };

    private static void AssertContains(string expected, string html) =>
        Assert.Contains(expected, html, StringComparison.Ordinal);

    private static void AssertLacks(string unexpected, string html) =>
        Assert.DoesNotContain(unexpected, html, StringComparison.Ordinal);

    #region RenderSecurityPage Tests

    private static string RenderSecurityPage(
        InteractivePageForm form,
        IReadOnlyList<InteractiveSecurityFactor> factors,
        IReadOnlyList<InteractiveSecondFactorOption> kinds
    )
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderSecurityPage(
            writer,
            Frame,
            form,
            new InteractiveSecurityView { Factors = factors, Kinds = kinds }
        );
        return writer.WrittenSpan.ToString();
    }

    private static InteractiveSecurityFactor CreateFactor(
        bool isSuspended,
        DateTimeOffset? lastUsedWhen
    ) =>
        new(
            new InteractiveSecondFactorCredential
            {
                CredentialId = "credential-1",
                Kind = "totp",
                Name = "<My> phone",
                CreatedWhen = new DateTimeOffset(2027, 1, 1, 1, 30, 0, TimeSpan.FromHours(2)),
                LastUsedWhen = lastUsedWhen,
                IsSuspended = isSuspended,
            },
            "Authenticator app"
        );

    [Fact]
    public void RenderSecurityPage_NoFactor_SaysSoAndOffersTheKinds()
    {
        var html = RenderSecurityPage(Form, [], [TotpOption]);

        AssertContains("id=\"no-second-factors\"", html);
        AssertLacks("id=\"second-factors\"", html);
        AssertContains(
            "<form id=\"add-second-factor\" method=\"post\" action=\"security/enroll/begin\">",
            html
        );
        AssertContains("name=\"kind\" type=\"submit\" value=\"totp\"", html);
        AssertContains("Authenticator &lt;app&gt;", html);
        AssertContains(TokenField, html);
        AssertContains(LocaleField, html);
        AssertContains("<a href=\"./\">", html);
    }

    [Fact]
    public void RenderSecurityPage_KindThatRequiresScript_HidesItsButton()
    {
        var option = new InteractiveSecondFactorOption
        {
            Kind = "passkey",
            DisplayName = "Passkey",
            RequiresScript = true,
        };

        var html = RenderSecurityPage(Form, [], [option]);

        AssertContains(
            "<p hidden><button name=\"kind\" type=\"submit\" value=\"passkey\">Passkey</button></p>",
            html
        );
    }

    [Fact]
    public void RenderSecurityPage_Factor_ListsItWithItsMomentsAndAFormThatRemovesIt()
    {
        var factor = CreateFactor(
            isSuspended: false,
            new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero)
        );

        var html = RenderSecurityPage(Form, [factor], []);

        AssertContains("<li data-credential-id=\"credential-1\"><strong>&lt;My&gt; phone", html);
        AssertContains(
            "<time data-moment=\"added\" datetime=\"2026-12-31T23:30:00Z\">2026-12-31</time>",
            html
        );
        AssertContains(
            "<time data-moment=\"last-used\" datetime=\"2027-01-02T03:04:05Z\">2027-01-02</time>",
            html
        );
        AssertContains("<form method=\"post\" action=\"security/remove\">", html);
        AssertContains("name=\"credential_id\" value=\"credential-1\"", html);
        AssertContains(TokenField, html);
        AssertLacks("add-second-factor", html);
        AssertLacks(TestLocales.Xx.Messages.SecuritySuspended, html);
    }

    [Fact]
    public void RenderSecurityPage_Factor_OffersItsRename()
    {
        var html = RenderSecurityPage(Form, [CreateFactor(isSuspended: false, null)], []);

        AssertContains("<form method=\"post\" action=\"security/rename\" class=\"rename\">", html);
        AssertContains(
            "name=\"name\" type=\"text\" maxlength=\"64\" value=\"&lt;My&gt; phone\"",
            html
        );
        AssertContains("aria-label=\"" + TestLocales.Xx.Messages.FactorNameLabel + "\"", html);
        AssertContains(TestLocales.Xx.Messages.SecurityRenameButton, html);
        AssertLacks("data-registered-elsewhere", html);
    }

    [Fact]
    public void RenderSecurityPage_PasskeyElsewhere_SaysSo()
    {
        var factor = new InteractiveSecurityFactor(
            new InteractiveSecondFactorCredential
            {
                CredentialId = "credential-1",
                Kind = "passkey",
                Name = "Key",
                CreatedWhen = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero),
                IsRegisteredElsewhere = true,
            },
            "Passkey"
        );

        var html = RenderSecurityPage(Form, [factor], []);

        AssertContains("<em data-registered-elsewhere>", html);
        AssertContains(TestLocales.Xx.Messages.PasskeyOtherAddress, html);
    }

    [Fact]
    public void RenderSecurityPage_SuspendedFactorNeverUsed_SaysBoth()
    {
        var html = RenderSecurityPage(Form, [CreateFactor(isSuspended: true, null)], []);

        AssertContains("data-suspended>", html);
        AssertContains(TestLocales.Xx.Messages.SecuritySuspended, html);
        AssertContains(TestLocales.Xx.Messages.SecurityNeverUsed, html);
        AssertLacks("data-moment=\"last-used\"", html);
    }

    [Fact]
    public void RenderSecurityPage_Messages_ShowsThem()
    {
        var form = Form with { ErrorMessage = "An error", StatusMessage = "A status" };

        var html = RenderSecurityPage(form, [], []);

        AssertContains("<p id=\"error\" role=\"alert\" class=\"auth-error\">An error", html);
        AssertContains("<p id=\"status\" role=\"status\" class=\"auth-status\">A status", html);
    }

    #endregion

    #region RenderSecurityConfirmPage Tests

    private static string RenderSecurityConfirmPage(InteractiveSecurityConfirmView view)
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderSecurityConfirmPage(
            writer,
            Frame,
            Form with
            {
                ReturnUrl = "/acme/account/security",
                ErrorMessage = "An error",
            },
            view
        );
        return writer.WrittenSpan.ToString();
    }

    [Fact]
    public void RenderSecurityConfirmPage_Password_AsksForItAlone()
    {
        var html = RenderSecurityConfirmPage(
            new InteractiveSecurityConfirmView
            {
                AsksForPassword = true,
                AsksForCode = false,
                Kinds = [],
            }
        );

        AssertContains("<form method=\"post\" action=\"security/confirm\">", html);
        AssertContains("id=\"password\" name=\"password\" type=\"password\"", html);
        AssertContains("name=\"ReturnUrl\" value=\"/acme/account/security\"", html);
        AssertContains(TokenField, html);
        AssertContains("An error", html);
        AssertLacks("id=\"code\"", html);
        AssertLacks("name=\"kind\"", html);
    }

    [Fact]
    public void RenderSecurityConfirmPage_CodeWithAChoice_AsksForItAndOffersTheOtherKinds()
    {
        var html = RenderSecurityConfirmPage(
            new InteractiveSecurityConfirmView
            {
                AsksForPassword = false,
                AsksForCode = true,
                Kinds = [TotpOption],
            }
        );

        AssertContains("id=\"code\" name=\"code\" type=\"text\"", html);
        AssertContains("id=\"confirm-code\"", html);
        AssertContains("name=\"kind\" type=\"submit\" value=\"totp\"", html);
        AssertContains(TestLocales.Xx.Messages.SecondFactorChooserPrompt, html);
        AssertLacks("id=\"password\"", html);
    }

    [Fact]
    public void RenderSecurityConfirmPage_ScriptOptions_WritesThemAndThePasskeyButton()
    {
        var html = RenderSecurityConfirmPage(
            new InteractiveSecurityConfirmView
            {
                AsksForPassword = false,
                AsksForCode = true,
                Kinds = [],
                ScriptOptions = "{\"challenge\":\"a<b\"}",
            }
        );

        AssertContains(
            "data-webauthn-options=\"{&quot;challenge&quot;:&quot;a&lt;b&quot;}\"",
            html
        );
        AssertContains("id=\"passkey-requires-script\"", html);
        AssertContains("id=\"code\" name=\"code\" type=\"hidden\"", html);
        AssertContains("<button id=\"confirm-code\" type=\"submit\" disabled>", html);
        AssertContains(TestLocales.Xx.Messages.PasskeyUseButton, html);
        AssertLacks("type=\"text\"", html);
    }

    [Fact]
    public void RenderSecurityPage_RecoveryCodes_ShowsTheCodesLeft()
    {
        var factor = new InteractiveSecurityFactor(
            new InteractiveSecondFactorCredential
            {
                CredentialId = "credential-2",
                Kind = "recovery_code",
                Name = "Recovery codes",
                CreatedWhen = new DateTimeOffset(2027, 1, 1, 1, 30, 0, TimeSpan.Zero),
                RemainingCodes = 7,
            },
            "Recovery codes"
        );
        var recoveryOption = new InteractiveSecondFactorOption
        {
            Kind = "recovery_code",
            DisplayName = "Recovery codes",
        };

        var html = RenderSecurityPage(Form, [factor], [recoveryOption]);

        AssertContains(
            "<span data-remaining-codes=\"7\">Xx RecoveryCodesRemainingFormat 7</span>",
            html
        );
        AssertContains(
            ">" + TestLocales.Xx.Messages.RecoveryCodesGenerateButton + "</button>",
            html
        );
        AssertLacks("id=\"recovery-codes-missing\"", html);
    }

    [Fact]
    public void RenderSecurityPage_AuthenticatorWithoutCodes_PointsToThem()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderSecurityPage(
            writer,
            Frame,
            Form,
            new InteractiveSecurityView
            {
                Factors = [CreateFactor(isSuspended: false, lastUsedWhen: null)],
                Kinds = [TotpOption],
                IsMissingRecoveryCodes = true,
            }
        );
        var html = writer.WrittenSpan.ToString();

        AssertContains(
            "<p id=\"recovery-codes-missing\">"
                + TestLocales.Xx.Messages.RecoveryCodesMissing
                + "</p>",
            html
        );
        AssertLacks("data-remaining-codes", html);
    }

    #endregion

    #region RenderSecurityEnrollPage Tests

    [Fact]
    public void RenderSecurityEnrollPage_Always_ShowsTheSetupAsTextAndPostsTheCode()
    {
        using var setup = new InteractiveSecondFactorSetup(
            Secret.Create("ABCD EFGH".AsSpan()),
            Secret.Create("otpauth://totp/a:b?secret=ABCDEFGH&issuer=a".AsSpan())
        );
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderSecurityEnrollPage(
            writer,
            Frame,
            Form with
            {
                ErrorMessage = "An error",
            },
            new InteractiveSecurityEnrollView("totp", "Authenticator app", "flow-1", 40, setup)
        );
        var html = writer.WrittenSpan.ToString();

        AssertContains("<code id=\"setup-key\">ABCD EFGH</code>", html);
        AssertContains(
            "<code id=\"setup-uri\">otpauth://totp/a:b?secret=ABCDEFGH&amp;issuer=a</code>",
            html
        );
        AssertContains("<form method=\"post\" action=\"security/enroll\">", html);
        AssertContains("name=\"kind\" value=\"totp\"", html);
        AssertContains("name=\"flow\" value=\"flow-1\"", html);
        AssertContains("id=\"code\" name=\"code\" type=\"text\"", html);
        AssertContains("id=\"factor-name\" name=\"name\"", html);
        AssertContains("maxlength=\"40\" value=\"Authenticator app\"", html);
        AssertContains(TokenField, html);
        AssertContains(LocaleField, html);
        AssertContains("An error", html);
    }

    [Fact]
    public void RenderSecurityEnrollPage_ScriptOptions_WritesThemAndNoSetupKey()
    {
        using var setup = new InteractiveSecondFactorSetup("{\"challenge\":\"a<b\"}");
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderSecurityEnrollPage(
            writer,
            Frame,
            Form,
            new InteractiveSecurityEnrollView("passkey", "Passkey", "flow-1", 40, setup)
        );
        var html = writer.WrittenSpan.ToString();

        AssertContains("id=\"webauthn-options\"", html);
        AssertContains(
            "data-webauthn-options=\"{&quot;challenge&quot;:&quot;a&lt;b&quot;}\"",
            html
        );
        AssertContains("id=\"passkey-requires-script\"", html);
        AssertContains("id=\"code\" name=\"code\" type=\"hidden\"", html);
        Assert.DoesNotContain("setup-key", html);
    }

    [Fact]
    public void RenderSignInEnrollPage_Kinds_OffersEachAndPostsToTheEnrollment()
    {
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderSignInEnrollPage(
            writer,
            Frame,
            Form,
            [TotpOption]
        );
        var html = writer.WrittenSpan.ToString();

        AssertContains("<main class=\"auth-card\" id=\"login-enroll\">", html);
        AssertContains("<form method=\"post\" action=\"login/enroll\">", html);
        AssertContains("Xx security add title", html);
        AssertContains("Xx EnrollRequiredPrompt", html);
        AssertContains("name=\"kind\" type=\"submit\" value=\"totp\"", html);
        AssertContains("Authenticator &lt;app&gt;", html);
        AssertContains(TokenField, html);
        AssertContains(LocaleField, html);
    }

    [Fact]
    public void RenderSecurityEnrollPage_SignInFormAction_PostsThereWithoutTheSecurityLink()
    {
        using var setup = new InteractiveSecondFactorSetup(
            Secret.Create("ABCD EFGH".AsSpan()),
            Secret.Create("otpauth://totp/a:b?secret=ABCDEFGH&issuer=a".AsSpan())
        );
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderSecurityEnrollPage(
            writer,
            Frame,
            Form,
            new InteractiveSecurityEnrollView(
                "totp",
                "Authenticator app",
                "flow-1",
                40,
                setup,
                InteractiveAuthenticationPageRenderer.LoginEnrollSetupFormAction
            )
        );
        var html = writer.WrittenSpan.ToString();

        AssertContains("<form method=\"post\" action=\"login/enroll/setup\">", html);
        AssertLacks("action=\"security/enroll\"", html);
        AssertLacks("<a href=\"security\">", html);
    }

    #endregion

    #region RenderRecoveryCodesPage Tests

    [Fact]
    public void RenderRecoveryCodesPage_Always_ListsEachCode()
    {
        using var codes = Secret.Create("AAAA-1111\nBBBB-2222\r\nCCCC-<3>\n".AsSpan());
        var writer = new ArrayBufferWriter<char>();
        InteractiveAuthenticationPageRenderer.RenderRecoveryCodesPage(
            writer,
            Frame,
            "Recovery <codes>",
            codes
        );
        var html = writer.WrittenSpan.ToString();

        AssertContains(
            "<main class=\"auth-card\" id=\"recovery-codes-page\"><h1>Recovery &lt;codes&gt;</h1>",
            html
        );
        AssertContains(TestLocales.Xx.Messages.RecoveryCodesPrompt, html);
        AssertContains("<ol id=\"recovery-codes\">", html);
        AssertContains("<li><code>AAAA-1111</code></li>", html);
        AssertContains("<li><code>BBBB-2222</code></li>", html);
        AssertContains("<li><code>CCCC-&lt;3&gt;</code></li>", html);
        AssertContains("<a href=\"security\">", html);
    }

    #endregion
}
