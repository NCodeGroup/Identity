// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// The text of the pages the interactive surface renders on the server, and of the mail it sends, in one locale: the
/// no-JavaScript login, consent, logout confirmation, security, authorization error and too-many-requests pages, the
/// pages that continue a redirect sign-in, and the messages the login page shows for a sign-in that fails. Every page
/// value is written HTML-encoded, so a message holds plain text; the mail subjects and body formats are plain text the
/// mail carries as they are.
/// </summary>
// See ADR-1402.
[PublicAPI]
public sealed record InteractiveMessages
{
    /// <summary>
    /// Gets the heading and the document title of the login page.
    /// </summary>
    public required string SignInTitle { get; init; }

    /// <summary>
    /// Gets the label of the username field.
    /// </summary>
    public required string UsernameLabel { get; init; }

    /// <summary>
    /// Gets the label of the field that picks the connection to sign in through.
    /// </summary>
    public required string ConnectionLabel { get; init; }

    /// <summary>
    /// Gets the label of the password field.
    /// </summary>
    public required string PasswordLabel { get; init; }

    /// <summary>
    /// Gets the text of the button that submits the login form.
    /// </summary>
    public required string SignInButton { get; init; }

    /// <summary>
    /// Gets the text of the login page's cancel button, which declines the authorization request the sign-in serves.
    /// </summary>
    public required string CancelSignInButton { get; init; }

    /// <summary>
    /// Gets the heading and the document title of the consent page.
    /// </summary>
    public required string AuthorizeAccessTitle { get; init; }

    /// <summary>
    /// Gets the sentence that introduces the requested scopes on the consent page, in which the <c>{0}</c> placeholder
    /// stands for the name of the application that requests access.
    /// </summary>
    public required string ConsentPromptFormat { get; init; }

    /// <summary>
    /// Gets the text of the button that denies the consent.
    /// </summary>
    public required string DenyButton { get; init; }

    /// <summary>
    /// Gets the text of the button that grants the consent.
    /// </summary>
    public required string AllowButton { get; init; }

    /// <summary>
    /// Gets the heading and the document title of the logout confirmation page.
    /// </summary>
    public required string SignOutTitle { get; init; }

    /// <summary>
    /// Gets the question the logout confirmation page asks.
    /// </summary>
    public required string SignOutQuestion { get; init; }

    /// <summary>
    /// Gets the text of the button that declines the logout.
    /// </summary>
    public required string StaySignedInButton { get; init; }

    /// <summary>
    /// Gets the text of the button that confirms the logout.
    /// </summary>
    public required string SignOutButton { get; init; }

    /// <summary>
    /// Gets the heading and the document title of the authorization error page.
    /// </summary>
    public required string AuthorizationErrorTitle { get; init; }

    /// <summary>
    /// Gets the heading and the document title of the page a browser shows when a rate limit refuses a page navigation.
    /// </summary>
    public required string TooManyRequestsTitle { get; init; }

    /// <summary>
    /// Gets the message the page a browser shows when a rate limit refuses a page navigation tells the end user.
    /// </summary>
    public required string TooManyRequestsMessage { get; init; }

    /// <summary>
    /// Gets the message the login page shows when the username or the password is incorrect.
    /// </summary>
    public required string InvalidCredentialsError { get; init; }

    /// <summary>
    /// Gets the message the login page shows when the username or the password is missing.
    /// </summary>
    public required string MissingCredentialsError { get; init; }

    /// <summary>
    /// Gets the message the login and forgot-password pages show when no connection is chosen.
    /// </summary>
    public required string ConnectionRequiredError { get; init; }

    /// <summary>
    /// Gets the message the login and forgot-password pages show when the chosen connection is not available.
    /// </summary>
    public required string ConnectionUnavailableError { get; init; }

    /// <summary>
    /// Gets the message the login page shows when the account is refused a sign-in.
    /// </summary>
    public required string AccessDeniedError { get; init; }

    /// <summary>
    /// Gets the message the login page shows for any other sign-in failure.
    /// </summary>
    public required string SignInFailedError { get; init; }

    /// <summary>
    /// Gets the message the login page shows when a sign-in through a redirect connection does not complete.
    /// </summary>
    public required string ConnectionFailedError { get; init; }

    /// <summary>
    /// Gets the message the error page shows when a redirect sign-in's transaction has expired or was already used.
    /// </summary>
    public required string SignInExpiredError { get; init; }

    /// <summary>
    /// Gets the text of the link from the login page to the forgot-password page.
    /// </summary>
    public required string ForgotPasswordLink { get; init; }

    /// <summary>
    /// Gets the message the login page shows after a password reset.
    /// </summary>
    public required string PasswordResetStatus { get; init; }

    /// <summary>
    /// Gets the heading and the document title of the forgot-password page.
    /// </summary>
    public required string ForgotPasswordTitle { get; init; }

    /// <summary>
    /// Gets the sentence that asks for the user name on the forgot-password page.
    /// </summary>
    public required string ForgotPasswordPrompt { get; init; }

    /// <summary>
    /// Gets the text of the button that asks for a code to be sent.
    /// </summary>
    public required string SendCodeButton { get; init; }

    /// <summary>
    /// Gets the heading and the document title of the reset-password page.
    /// </summary>
    public required string ResetPasswordTitle { get; init; }

    /// <summary>
    /// Gets the sentence that asks for the code and a new password on the reset-password page.
    /// </summary>
    public required string ResetPasswordPrompt { get; init; }

    /// <summary>
    /// Gets the label of the field that takes an email code.
    /// </summary>
    public required string CodeLabel { get; init; }

    /// <summary>
    /// Gets the label of the field that takes the new password.
    /// </summary>
    public required string NewPasswordLabel { get; init; }

    /// <summary>
    /// Gets the label of the field that confirms the new password.
    /// </summary>
    public required string ConfirmPasswordLabel { get; init; }

    /// <summary>
    /// Gets the text of the button that resets the password.
    /// </summary>
    public required string ResetPasswordButton { get; init; }

    /// <summary>
    /// Gets the heading and the document title of the sign-in code page.
    /// </summary>
    public required string SignInCodeTitle { get; init; }

    /// <summary>
    /// Gets the sentence that asks for the code on the sign-in code page.
    /// </summary>
    public required string SignInCodePrompt { get; init; }

    /// <summary>
    /// Gets the text of the button that submits an email code.
    /// </summary>
    public required string VerifyCodeButton { get; init; }

    /// <summary>
    /// Gets the text of the button that asks for another code.
    /// </summary>
    public required string ResendCodeButton { get; init; }

    /// <summary>
    /// Gets the message the sign-in code page shows after it sends a code.
    /// </summary>
    public required string CodeSentStatus { get; init; }

    /// <summary>
    /// Gets the message shown when an email code is incorrect or has expired.
    /// </summary>
    public required string InvalidCodeError { get; init; }

    /// <summary>
    /// Gets the message shown when too many codes were requested.
    /// </summary>
    public required string TooManyCodesError { get; init; }

    /// <summary>
    /// Gets the message shown when the new password and its confirmation differ.
    /// </summary>
    public required string PasswordMismatchError { get; init; }

    /// <summary>
    /// Gets the message shown when the password policy refuses the new password.
    /// </summary>
    public required string PasswordRefusedError { get; init; }

    /// <summary>
    /// Gets the message the sign-in code page shows when the account has no email address.
    /// </summary>
    public required string NoEmailError { get; init; }

    /// <summary>
    /// Gets the message the sign-in code page shows for any other failure.
    /// </summary>
    public required string EmailCodeFailedError { get; init; }

    /// <summary>
    /// Gets the message the forgot-password, reset-password and sign-in code pages show when a field is empty.
    /// </summary>
    public required string MissingFieldsError { get; init; }

    /// <summary>
    /// Gets the subject of the mail that carries an email verification code.
    /// </summary>
    public required string VerificationMailSubject { get; init; }

    /// <summary>
    /// Gets the body of the mail that carries an email verification code, in which the <c>{0}</c> placeholder stands
    /// for the code and the <c>{1}</c> placeholder for the code's lifetime in whole minutes.
    /// </summary>
    public required string VerificationMailBodyFormat { get; init; }

    /// <summary>
    /// Gets the subject of the mail that carries a password reset code.
    /// </summary>
    public required string PasswordResetMailSubject { get; init; }

    /// <summary>
    /// Gets the body of the mail that carries a password reset code, in which the <c>{0}</c> placeholder stands for the
    /// code and the <c>{1}</c> placeholder for the code's lifetime in whole minutes.
    /// </summary>
    public required string PasswordResetMailBodyFormat { get; init; }

    /// <summary>
    /// Gets the subject of the mail that carries a sign-in code.
    /// </summary>
    public required string SignInMailSubject { get; init; }

    /// <summary>
    /// Gets the body of the mail that carries a sign-in code, in which the <c>{0}</c> placeholder stands for the code
    /// and the <c>{1}</c> placeholder for the code's lifetime in whole minutes.
    /// </summary>
    public required string SignInMailBodyFormat { get; init; }

    /// <summary>
    /// Gets the title of the pages that ask for a second factor and list the second factors to choose from.
    /// </summary>
    public required string SecondFactorTitle { get; init; }

    /// <summary>
    /// Gets the prompt of the page that asks for the code of a second factor the surface did not mail.
    /// </summary>
    public required string SecondFactorCodePrompt { get; init; }

    /// <summary>
    /// Gets the prompt of the page that lists the second factors an account can complete.
    /// </summary>
    public required string SecondFactorChooserPrompt { get; init; }

    /// <summary>
    /// Gets the label of the choice that mails a sign-in code.
    /// </summary>
    public required string EmailCodeOption { get; init; }

    /// <summary>
    /// Gets the label of the choice that asks for the code of an authenticator app.
    /// </summary>
    public required string AuthenticatorAppOption { get; init; }

    /// <summary>
    /// Gets the label of the choice that asks for a recovery code.
    /// </summary>
    public required string RecoveryCodeOption { get; init; }

    /// <summary>
    /// Gets the label of the choice that asks for a passkey.
    /// </summary>
    public required string PasskeyOption { get; init; }

    /// <summary>
    /// Gets the error the login page shows after a second factor was tried too many times.
    /// </summary>
    public required string TooManyAttemptsError { get; init; }

    /// <summary>
    /// Gets the heading and the document title of the security page.
    /// </summary>
    public required string SecurityTitle { get; init; }

    /// <summary>
    /// Gets the sentence that introduces the security page.
    /// </summary>
    public required string SecurityPrompt { get; init; }

    /// <summary>
    /// Gets the heading above the second factors the end user holds.
    /// </summary>
    public required string SecurityFactorsTitle { get; init; }

    /// <summary>
    /// Gets the sentence the security page shows to an end user who holds no second factor.
    /// </summary>
    public required string SecurityNoFactors { get; init; }

    /// <summary>
    /// Gets the heading above the kinds of second factor the end user can add.
    /// </summary>
    public required string SecurityAddTitle { get; init; }

    /// <summary>
    /// Gets the label of the date a second factor was added.
    /// </summary>
    public required string SecurityAddedLabel { get; init; }

    /// <summary>
    /// Gets the label of the date a second factor was last used.
    /// </summary>
    public required string SecurityLastUsedLabel { get; init; }

    /// <summary>
    /// Gets the text that stands for the date of a second factor that was never used.
    /// </summary>
    public required string SecurityNeverUsed { get; init; }

    /// <summary>
    /// Gets the note on a second factor that too many wrong codes suspended.
    /// </summary>
    public required string SecuritySuspended { get; init; }

    /// <summary>
    /// Gets the text of the button that removes a second factor.
    /// </summary>
    public required string SecurityRemoveButton { get; init; }

    /// <summary>
    /// Gets the message the security page shows after a second factor is added.
    /// </summary>
    public required string SecurityEnrolledStatus { get; init; }

    /// <summary>
    /// Gets the message the security page shows after a second factor is removed.
    /// </summary>
    public required string SecurityRemovedStatus { get; init; }

    /// <summary>
    /// Gets the text of the link to the account page.
    /// </summary>
    public required string BackToAccountLink { get; init; }

    /// <summary>
    /// Gets the sentence that asks for the password before a change of second factors.
    /// </summary>
    public required string SecurityConfirmPrompt { get; init; }

    /// <summary>
    /// Gets the sentence that asks for a code of a second factor before a change of second factors.
    /// </summary>
    public required string SecurityConfirmCodePrompt { get; init; }

    /// <summary>
    /// Gets the text of the button that submits the password before a change of second factors.
    /// </summary>
    public required string ContinueButton { get; init; }

    /// <summary>
    /// Gets the text of the button that continues a redirect sign-in in a browser that runs no script.
    /// </summary>
    public required string ConnectionContinueButton { get; init; }

    /// <summary>
    /// Gets the sentence the pages that continue a redirect sign-in show.
    /// </summary>
    public required string ConnectionContinuePrompt { get; init; }

    /// <summary>
    /// Gets the sentence that explains how to set an authenticator app up.
    /// </summary>
    public required string SecurityEnrollPrompt { get; init; }

    /// <summary>
    /// Gets the label of the key the end user types into an authenticator app.
    /// </summary>
    public required string SetupKeyLabel { get; init; }

    /// <summary>
    /// Gets the label of the URI an authenticator app opens.
    /// </summary>
    public required string SetupUriLabel { get; init; }

    /// <summary>
    /// Gets the label of the field that names a second factor.
    /// </summary>
    public required string FactorNameLabel { get; init; }

    /// <summary>
    /// Gets the text of the button that confirms a second factor.
    /// </summary>
    public required string SecurityEnrollButton { get; init; }

    /// <summary>
    /// Gets the name of the authenticator-app kind, which also names an authenticator whose end user gives it none.
    /// </summary>
    public required string AuthenticatorAppName { get; init; }

    /// <summary>
    /// Gets the message the confirmation page shows when the password is incorrect.
    /// </summary>
    public required string InvalidPasswordError { get; init; }

    /// <summary>
    /// Gets the message shown when the name of a second factor is refused, in which the <c>{0}</c> placeholder stands
    /// for the number of characters a name has at most.
    /// </summary>
    public required string InvalidNameErrorFormat { get; init; }

    /// <summary>
    /// Gets the message shown when a pending second factor expired or took too many wrong codes.
    /// </summary>
    public required string EnrollmentEndedError { get; init; }

    /// <summary>
    /// Gets the message shown when the end user holds as many second factors of a kind as they can.
    /// </summary>
    public required string TooManyFactorsError { get; init; }

    /// <summary>
    /// Gets the message shown when no second factor of the end user can confirm a change.
    /// </summary>
    public required string SecondFactorUnavailableError { get; init; }

    /// <summary>
    /// Gets the message the confirmation page shows after too many wrong codes.
    /// </summary>
    public required string ConfirmTooManyAttemptsError { get; init; }

    /// <summary>
    /// Gets the subject of the mail that tells the end user a second factor was added.
    /// </summary>
    public required string SecondFactorAddedMailSubject { get; init; }

    /// <summary>
    /// Gets the body of the mail that tells the end user a second factor was added, in which the <c>{0}</c> placeholder
    /// stands for the name of its kind.
    /// </summary>
    public required string SecondFactorAddedMailBodyFormat { get; init; }

    /// <summary>
    /// Gets the subject of the mail that tells the end user a second factor was removed.
    /// </summary>
    public required string SecondFactorRemovedMailSubject { get; init; }

    /// <summary>
    /// Gets the body of the mail that tells the end user a second factor was removed, in which the <c>{0}</c>
    /// placeholder stands for the name of its kind.
    /// </summary>
    public required string SecondFactorRemovedMailBodyFormat { get; init; }

    /// <summary>
    /// Gets the name of the passkey kind on the security page.
    /// </summary>
    public required string PasskeyName { get; init; }

    /// <summary>
    /// Gets the name of the recovery code kind on the security page.
    /// </summary>
    public required string RecoveryCodesName { get; init; }

    /// <summary>
    /// Gets the text a page without script shows where a passkey would be offered.
    /// </summary>
    public required string PasskeyRequiresScript { get; init; }

    /// <summary>
    /// Gets the prompt of the page that registers a passkey.
    /// </summary>
    public required string PasskeyEnrollPrompt { get; init; }

    /// <summary>
    /// Gets the label of the button that creates a passkey.
    /// </summary>
    public required string PasskeyCreateButton { get; init; }

    /// <summary>
    /// Gets the prompt of the page that signs in with a passkey.
    /// </summary>
    public required string PasskeySignInPrompt { get; init; }

    /// <summary>
    /// Gets the label of the button that signs in with a passkey.
    /// </summary>
    public required string PasskeyUseButton { get; init; }

    /// <summary>
    /// Gets the message shown when a passkey's response is refused.
    /// </summary>
    public required string InvalidPasskeyError { get; init; }

    /// <summary>
    /// Gets the label of a passkey registered for another address of the tenant.
    /// </summary>
    public required string PasskeyOtherAddress { get; init; }

    /// <summary>
    /// Gets the label of the button that renames a second factor.
    /// </summary>
    public required string SecurityRenameButton { get; init; }

    /// <summary>
    /// Gets the status shown after a second factor is renamed.
    /// </summary>
    public required string SecurityRenamedStatus { get; init; }

    /// <summary>
    /// Gets the prompt of the page that shows a new set of recovery codes.
    /// </summary>
    public required string RecoveryCodesPrompt { get; init; }

    /// <summary>
    /// Gets the count of recovery codes left, in which the <c>{0}</c> placeholder stands for the count.
    /// </summary>
    public required string RecoveryCodesRemainingFormat { get; init; }

    /// <summary>
    /// Gets the note of the security page for an account that holds an authenticator and no recovery codes.
    /// </summary>
    public required string RecoveryCodesMissing { get; init; }

    /// <summary>
    /// Gets the label of the button that generates a set of recovery codes.
    /// </summary>
    public required string RecoveryCodesGenerateButton { get; init; }

    /// <summary>
    /// Gets the prompt of the page that signs in with a recovery code.
    /// </summary>
    public required string RecoveryCodePrompt { get; init; }

    /// <summary>
    /// Gets the subject of the mail that tells the end user a new set of recovery codes was generated.
    /// </summary>
    public required string RecoveryCodesMailSubject { get; init; }

    /// <summary>
    /// Gets the body of the mail that tells the end user a new set of recovery codes was generated.
    /// </summary>
    public required string RecoveryCodesMailBody { get; init; }

    /// <summary>
    /// Gets the subject of the mail that tells the end user a recovery code signed in.
    /// </summary>
    public required string RecoveryCodeUsedMailSubject { get; init; }

    /// <summary>
    /// Gets the body of the mail that tells the end user a recovery code signed in, in which the <c>{0}</c> placeholder
    /// stands for the count of codes left.
    /// </summary>
    public required string RecoveryCodeUsedMailBodyFormat { get; init; }

    /// <summary>
    /// Gets the prompt of the page that enrolls a second factor during a sign-in.
    /// </summary>
    public required string EnrollRequiredPrompt { get; init; }
}
