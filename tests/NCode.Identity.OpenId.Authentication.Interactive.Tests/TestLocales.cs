// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

namespace NCode.Identity.OpenId.Authentication.Interactive.Tests;

/// <summary>
/// Locales of the tests' own, so a test of a component that renders or selects a locale proves how the component treats
/// a locale rather than the shipped wording, which <see cref="InteractiveLocalesTests"/> covers. The accented text of
/// <see cref="Xx"/> proves a renderer encodes a message.
/// </summary>
internal static class TestLocales
{
    public static InteractiveLocale Xx { get; } =
        new(
            "xx",
            new InteractiveMessages
            {
                SignInTitle = "Xx sign-in title",
                UsernameLabel = "Xx username",
                ConnectionLabel = "Xx connection",
                PasswordLabel = "Xx password",
                SignInButton = "Xx sign-in button",
                CancelSignInButton = "Xx cancel sign-in button",
                AuthorizeAccessTitle = "Xx authorize title",
                ConsentPromptFormat = "{0} xx consent prompt:",
                DenyButton = "Xx deny",
                AllowButton = "Xx allow",
                SignOutTitle = "Xx sign-out titlé",
                SignOutQuestion = "Xx sign-out question?",
                StaySignedInButton = "Xx stay signéd in",
                SignOutButton = "Xx sign-out button",
                AuthorizationErrorTitle = "Xx error title",
                TooManyRequestsTitle = "Xx too many requests title",
                TooManyRequestsMessage = "Xx too many requests message",
                InvalidCredentialsError = "Xx invalid credentials",
                MissingCredentialsError = "Xx missing credentials",
                ConnectionRequiredError = "Xx connection required",
                ConnectionUnavailableError = "Xx connection unavailable",
                AccessDeniedError = "Xx access denied",
                SignInFailedError = "Xx sign-in failed",
                ConnectionFailedError = "Xx connection failed",
                SignInExpiredError = "Xx sign-in expired",
                ForgotPasswordLink = "Xx forgot link",
                PasswordResetStatus = "Xx password reset",
                ForgotPasswordTitle = "Xx forgot title",
                ForgotPasswordPrompt = "Xx forgot prompt",
                SendCodeButton = "Xx send code",
                ResetPasswordTitle = "Xx reset title",
                ResetPasswordPrompt = "Xx reset prompt",
                CodeLabel = "Xx code",
                NewPasswordLabel = "Xx new password",
                ConfirmPasswordLabel = "Xx confirm password",
                ResetPasswordButton = "Xx reset button",
                SignInCodeTitle = "Xx sign-in code title",
                SignInCodePrompt = "Xx sign-in code prompt",
                VerifyCodeButton = "Xx verify",
                ResendCodeButton = "Xx resend",
                CodeSentStatus = "Xx code sent",
                InvalidCodeError = "Xx invalid code",
                TooManyCodesError = "Xx too many codes",
                PasswordMismatchError = "Xx password mismatch",
                PasswordRefusedError = "Xx password refused",
                NoEmailError = "Xx no email",
                EmailCodeFailedError = "Xx email code failed",
                MissingFieldsError = "Xx missing fields",
                VerificationMailSubject = "Xx verification subject",
                VerificationMailBodyFormat = "Xx verification {0} {1}",
                PasswordResetMailSubject = "Xx reset subject",
                PasswordResetMailBodyFormat = "Xx reset {0} {1}",
                SignInMailSubject = "Xx sign-in subject",
                SignInMailBodyFormat = "Xx sign-in {0} {1}",
                SecondFactorTitle = "Xx second factor title",
                SecondFactorCodePrompt = "Xx second factor code prompt",
                SecondFactorChooserPrompt = "Xx second factor chooser prompt",
                EmailCodeOption = "Xx email code option",
                AuthenticatorAppOption = "Xx authenticator app option",
                RecoveryCodeOption = "Xx recovery code option",
                PasskeyOption = "Xx passkey option",
                TooManyAttemptsError = "Xx too many attempts",
                ConnectionContinueButton = "Xx connection continue button",
                ConnectionContinuePrompt = "Xx connection continue prompt",
                SecurityTitle = "Xx security title",
                SecurityPrompt = "Xx security prompt",
                SecurityFactorsTitle = "Xx security factors title",
                SecurityNoFactors = "Xx security no factors",
                SecurityAddTitle = "Xx security add title",
                SecurityAddedLabel = "Xx security added label",
                SecurityLastUsedLabel = "Xx security last used label",
                SecurityNeverUsed = "Xx security never used",
                SecuritySuspended = "Xx security suspended",
                SecurityRemoveButton = "Xx security remove button",
                SecurityEnrolledStatus = "Xx security enrolled status",
                SecurityRemovedStatus = "Xx security removed status",
                BackToAccountLink = "Xx back to account link",
                SecurityConfirmPrompt = "Xx security confirm prompt",
                SecurityConfirmCodePrompt = "Xx security confirm code prompt",
                ContinueButton = "Xx continue button",
                SecurityEnrollPrompt = "Xx security enroll prompt",
                SetupKeyLabel = "Xx setup key label",
                SetupUriLabel = "Xx setup uri label",
                FactorNameLabel = "Xx factor name label",
                SecurityEnrollButton = "Xx security enroll button",
                AuthenticatorAppName = "Xx authenticator app name",
                InvalidPasswordError = "Xx invalid password error",
                InvalidNameErrorFormat = "Xx invalid name error {0}",
                EnrollmentEndedError = "Xx enrollment ended error",
                TooManyFactorsError = "Xx too many factors error",
                SecondFactorUnavailableError = "Xx second factor unavailable error",
                ConfirmTooManyAttemptsError = "Xx confirm too many attempts error",
                SecondFactorAddedMailSubject = "Xx second factor added mail subject",
                SecondFactorAddedMailBodyFormat = "Xx second factor added mail body format {0}",
                SecondFactorRemovedMailSubject = "Xx second factor removed mail subject",
                SecondFactorRemovedMailBodyFormat = "Xx second factor removed mail body format {0}",
            }
        );

    public static InteractiveLocale Yy { get; } =
        Xx with
        {
            LanguageTag = "yy",
            Messages = Xx.Messages with { SignInTitle = "Yy sign-in title" },
        };
}
