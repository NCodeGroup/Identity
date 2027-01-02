// Copyright © NCode Group
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using JetBrains.Annotations;

namespace NCode.Identity.OpenId.Authentication.Interactive;

/// <summary>
/// The locales the interactive surface ships, which <c>AddInteractiveAuthentication</c> registers in the order of
/// <see cref="All"/>, English first, ahead of the locales a host registers under other tags, whatever the order of the
/// registration calls, so English is the surface's default language for a tenant that sets no <c>default_ui_locale</c>.
/// A host that changes the wording of a page registers a locale built from one of these with its own
/// <see cref="InteractiveMessages"/> through <c>AddInteractiveLocale</c>, which takes the shipped locale's place.
/// </summary>
/// <remarks>
/// The single-page bundle that mounts over the server-rendered pages carries the same wording for each of these locales
/// in catalogs of its own, so the page the server renders and the page the bundle draws over it read the same.
/// </remarks>
// The bundle's catalogs are frontend/apps/auth/src/i18n/{en,de,es,fr}.ts. A change to a page's wording in one of these
// locales is made in both: InteractiveLocalesTests reads the catalogs from the build output and fails when a catalog
// lacks a message both sides word. The names of the kinds of second factor are worded here alone: the page carries
// them, and the bundle shows them as they are. See ADR-1402.
[PublicAPI]
public static class InteractiveLocales
{
    /// <summary>
    /// Gets the English locale, <c>en</c>.
    /// </summary>
    public static InteractiveLocale English { get; } =
        new(
            "en",
            new InteractiveMessages
            {
                SignInTitle = "Sign in",
                UsernameLabel = "Username",
                ConnectionLabel = "Sign in with",
                PasswordLabel = "Password",
                SignInButton = "Sign in",
                CancelSignInButton = "Cancel",
                AuthorizeAccessTitle = "Authorize access",
                ConsentPromptFormat =
                    "{0} is requesting access to your account. Choose what to allow:",
                DenyButton = "Deny",
                AllowButton = "Allow",
                SignOutTitle = "Sign out",
                SignOutQuestion = "Do you want to sign out?",
                StaySignedInButton = "Stay signed in",
                SignOutButton = "Sign out",
                AuthorizationErrorTitle = "Authorization error",
                TooManyRequestsTitle = "Too many requests",
                TooManyRequestsMessage =
                    "Too many requests have come in. Wait a minute, then try again.",
                InvalidCredentialsError = "The username or password is incorrect.",
                MissingCredentialsError = "Enter both a username and a password.",
                ConnectionRequiredError = "Choose a connection.",
                ConnectionUnavailableError =
                    "This connection is not available. Choose another one.",
                AccessDeniedError = "This account cannot sign in. Contact your administrator.",
                SignInFailedError = "Sign-in failed. Please try again.",
                ConnectionFailedError =
                    "The sign-in with the selected provider did not complete. Try again.",
                SignInExpiredError = "This sign-in has expired or was already used. Start again.",
                ForgotPasswordLink = "Forgot your password?",
                PasswordResetStatus =
                    "Your password has been reset. Sign in with your new password.",
                ForgotPasswordTitle = "Reset your password",
                ForgotPasswordPrompt =
                    "Enter your username. If its account has a verified email address, we will send a code to it.",
                SendCodeButton = "Send code",
                ResetPasswordTitle = "Choose a new password",
                ResetPasswordPrompt = "Enter the code from the email and choose a new password.",
                CodeLabel = "Code",
                NewPasswordLabel = "New password",
                ConfirmPasswordLabel = "Confirm new password",
                ResetPasswordButton = "Reset password",
                SignInCodeTitle = "Check your email",
                SignInCodePrompt =
                    "Enter the code we sent to your email address to finish signing in.",
                VerifyCodeButton = "Verify",
                ResendCodeButton = "Send a new code",
                CodeSentStatus = "We sent a new code.",
                InvalidCodeError = "The code is incorrect or has expired.",
                TooManyCodesError = "Too many codes were requested. Try again later.",
                PasswordMismatchError = "The passwords do not match.",
                PasswordRefusedError =
                    "Choose a different password: this one does not meet the requirements.",
                NoEmailError = "This account has no email address.",
                EmailCodeFailedError = "Something went wrong. Please try again.",
                MissingFieldsError = "Fill in every field.",
                VerificationMailSubject = "Verify your email address",
                VerificationMailBodyFormat =
                    "Your verification code is {0}. It expires in {1} minutes.\n\nIf you did not ask for this code, you can ignore this email.",
                PasswordResetMailSubject = "Reset your password",
                PasswordResetMailBodyFormat =
                    "Your password reset code is {0}. It expires in {1} minutes.\n\nIf you did not ask to reset your password, you can ignore this email. Your password has not changed.",
                SignInMailSubject = "Your sign-in code",
                SignInMailBodyFormat =
                    "Your sign-in code is {0}. It expires in {1} minutes.\n\nIf you are not signing in, someone else may know your password. Change it.",
                SecondFactorTitle = "Confirm your identity",
                SecondFactorCodePrompt =
                    "Enter the code from your authenticator to finish signing in.",
                SecondFactorChooserPrompt = "Choose how to confirm your identity.",
                EmailCodeOption = "Email me a code",
                AuthenticatorAppOption = "Use my authenticator app",
                RecoveryCodeOption = "Use a recovery code",
                PasskeyOption = "Use a passkey",
                TooManyAttemptsError = "Too many attempts. Sign in again later.",
                ConnectionContinueButton = "Continue",
                ConnectionContinuePrompt = "Continue to sign in.",
                SecurityTitle = "Sign-in security",
                SecurityPrompt =
                    "A second factor keeps your account safe when someone learns your password.",
                SecurityFactorsTitle = "Your second factors",
                SecurityNoFactors = "You have no second factor yet.",
                SecurityAddTitle = "Add a second factor",
                SecurityAddedLabel = "Added",
                SecurityLastUsedLabel = "Last used",
                SecurityNeverUsed = "Never",
                SecuritySuspended =
                    "Suspended after too many wrong codes. Remove it and add it again.",
                SecurityRemoveButton = "Remove",
                SecurityEnrolledStatus = "Your second factor was added.",
                SecurityRemovedStatus =
                    "The second factor was removed. Your other sessions were signed out.",
                BackToAccountLink = "Back to your account",
                SecurityConfirmPrompt = "Enter your password to change your second factors.",
                SecurityConfirmCodePrompt = "Enter a code from your second factor.",
                ContinueButton = "Continue",
                SecurityEnrollPrompt =
                    "Add this account to your authenticator app with the setup key. Then enter the code the app shows.",
                SetupKeyLabel = "Setup key",
                SetupUriLabel = "Setup address",
                FactorNameLabel = "Name for this second factor",
                SecurityEnrollButton = "Add",
                AuthenticatorAppName = "Authenticator app",
                InvalidPasswordError = "The password is incorrect.",
                InvalidNameErrorFormat = "Enter a name of at most {0} characters.",
                EnrollmentEndedError = "This setup has ended. Start again.",
                TooManyFactorsError = "Remove a second factor before you add another.",
                SecondFactorUnavailableError =
                    "No second factor can confirm this change. Contact your administrator.",
                ConfirmTooManyAttemptsError = "Too many attempts. Try again later.",
                SecondFactorAddedMailSubject = "A second factor was added to your account",
                SecondFactorAddedMailBodyFormat =
                    "This second factor was added to your account: {0}.\n\nIf you did not add it, change your password and contact your administrator.",
                SecondFactorRemovedMailSubject = "A second factor was removed from your account",
                SecondFactorRemovedMailBodyFormat =
                    "This second factor was removed from your account: {0}.\n\nIf you did not remove it, change your password and contact your administrator.",
                PasskeyName = "Passkey",
                RecoveryCodesName = "Recovery codes",
                PasskeyRequiresScript =
                    "A passkey needs JavaScript. Turn it on in your browser, or use another second factor.",
                PasskeyEnrollPrompt =
                    "Create a passkey with your device or security key. Then give it a name.",
                PasskeyCreateButton = "Create a passkey",
                PasskeySignInPrompt = "Use your passkey to finish signing in.",
                PasskeyUseButton = "Use my passkey",
                InvalidPasskeyError = "The passkey was not accepted. Try again.",
                PasskeyOtherAddress = "Registered for another address of this service",
                SecurityRenameButton = "Rename",
                SecurityRenamedStatus = "The second factor was renamed.",
                RecoveryCodesPrompt =
                    "Save these codes somewhere safe. Each one signs you in once when your other second factors are unavailable. They are not shown again.",
                RecoveryCodesRemainingFormat = "{0} recovery codes left",
                RecoveryCodesMissing =
                    "Your account has no recovery codes. Generate a set, so you can sign in when you lose your authenticator.",
                RecoveryCodesGenerateButton = "Generate new recovery codes",
                RecoveryCodePrompt = "Enter one of your recovery codes to finish signing in.",
                RecoveryCodesMailSubject = "New recovery codes for your account",
                RecoveryCodesMailBody =
                    "A new set of recovery codes was generated for your account, and the set before it was deleted.\n\nIf you did not generate it, change your password and contact your administrator.",
                RecoveryCodeUsedMailSubject = "A recovery code was used to sign in to your account",
                RecoveryCodeUsedMailBodyFormat =
                    "A recovery code was used to sign in to your account. {0} codes are left.\n\nIf you did not sign in, change your password and contact your administrator.",
                EnrollRequiredPrompt =
                    "Your account needs a second factor before you can sign in. Choose one to add.",
            }
        );

    /// <summary>
    /// Gets the German locale, <c>de</c>.
    /// </summary>
    public static InteractiveLocale German { get; } =
        new(
            "de",
            new InteractiveMessages
            {
                SignInTitle = "Anmelden",
                UsernameLabel = "Benutzername",
                ConnectionLabel = "Anmelden mit",
                PasswordLabel = "Passwort",
                SignInButton = "Anmelden",
                CancelSignInButton = "Abbrechen",
                AuthorizeAccessTitle = "Zugriff autorisieren",
                ConsentPromptFormat =
                    "{0} fordert Zugriff auf Ihr Konto an. Wählen Sie, was Sie erlauben möchten:",
                DenyButton = "Ablehnen",
                AllowButton = "Erlauben",
                SignOutTitle = "Abmelden",
                SignOutQuestion = "Möchten Sie sich abmelden?",
                StaySignedInButton = "Angemeldet bleiben",
                SignOutButton = "Abmelden",
                AuthorizationErrorTitle = "Autorisierungsfehler",
                TooManyRequestsTitle = "Zu viele Anfragen",
                TooManyRequestsMessage =
                    "Es sind zu viele Anfragen eingegangen. Warten Sie eine Minute und versuchen Sie es dann erneut.",
                InvalidCredentialsError = "Der Benutzername oder das Passwort ist falsch.",
                MissingCredentialsError =
                    "Geben Sie sowohl einen Benutzernamen als auch ein Passwort ein.",
                ConnectionRequiredError = "Wählen Sie eine Verbindung aus.",
                ConnectionUnavailableError =
                    "Diese Verbindung ist nicht verfügbar. Wählen Sie eine andere aus.",
                AccessDeniedError =
                    "Dieses Konto kann sich nicht anmelden. Wenden Sie sich an Ihren Administrator.",
                SignInFailedError =
                    "Die Anmeldung ist fehlgeschlagen. Bitte versuchen Sie es erneut.",
                ConnectionFailedError =
                    "Die Anmeldung über den gewählten Anbieter wurde nicht abgeschlossen. Versuchen Sie es erneut.",
                SignInExpiredError =
                    "Diese Anmeldung ist abgelaufen oder wurde bereits verwendet. Beginnen Sie erneut.",
                ForgotPasswordLink = "Passwort vergessen?",
                PasswordResetStatus =
                    "Ihr Passwort wurde zurückgesetzt. Melden Sie sich mit Ihrem neuen Passwort an.",
                ForgotPasswordTitle = "Passwort zurücksetzen",
                ForgotPasswordPrompt =
                    "Geben Sie Ihren Benutzernamen ein. Hat das Konto eine bestätigte E-Mail-Adresse, senden wir einen Code dorthin.",
                SendCodeButton = "Code senden",
                ResetPasswordTitle = "Neues Passwort wählen",
                ResetPasswordPrompt =
                    "Geben Sie den Code aus der E-Mail ein und wählen Sie ein neues Passwort.",
                CodeLabel = "Code",
                NewPasswordLabel = "Neues Passwort",
                ConfirmPasswordLabel = "Neues Passwort bestätigen",
                ResetPasswordButton = "Passwort zurücksetzen",
                SignInCodeTitle = "Prüfen Sie Ihre E-Mail",
                SignInCodePrompt =
                    "Geben Sie den Code ein, den wir an Ihre E-Mail-Adresse gesendet haben, um die Anmeldung abzuschließen.",
                VerifyCodeButton = "Bestätigen",
                ResendCodeButton = "Neuen Code senden",
                CodeSentStatus = "Wir haben einen neuen Code gesendet.",
                InvalidCodeError = "Der Code ist falsch oder abgelaufen.",
                TooManyCodesError =
                    "Es wurden zu viele Codes angefordert. Versuchen Sie es später erneut.",
                PasswordMismatchError = "Die Passwörter stimmen nicht überein.",
                PasswordRefusedError =
                    "Wählen Sie ein anderes Passwort: Dieses erfüllt die Anforderungen nicht.",
                NoEmailError = "Dieses Konto hat keine E-Mail-Adresse.",
                EmailCodeFailedError = "Etwas ist schiefgelaufen. Bitte versuchen Sie es erneut.",
                MissingFieldsError = "Füllen Sie alle Felder aus.",
                VerificationMailSubject = "E-Mail-Adresse bestätigen",
                VerificationMailBodyFormat =
                    "Ihr Bestätigungscode lautet {0}. Er läuft in {1} Minuten ab.\n\nWenn Sie diesen Code nicht angefordert haben, können Sie diese E-Mail ignorieren.",
                PasswordResetMailSubject = "Passwort zurücksetzen",
                PasswordResetMailBodyFormat =
                    "Ihr Code zum Zurücksetzen des Passworts lautet {0}. Er läuft in {1} Minuten ab.\n\nWenn Sie das Zurücksetzen Ihres Passworts nicht angefordert haben, können Sie diese E-Mail ignorieren. Ihr Passwort wurde nicht geändert.",
                SignInMailSubject = "Ihr Anmeldecode",
                SignInMailBodyFormat =
                    "Ihr Anmeldecode lautet {0}. Er läuft in {1} Minuten ab.\n\nWenn Sie sich nicht anmelden, kennt möglicherweise jemand anderes Ihr Passwort. Ändern Sie es.",
                SecondFactorTitle = "Bestätigen Sie Ihre Identität",
                SecondFactorCodePrompt =
                    "Geben Sie den Code aus Ihrem Authentifikator ein, um die Anmeldung abzuschließen.",
                SecondFactorChooserPrompt =
                    "Wählen Sie, wie Sie Ihre Identität bestätigen möchten.",
                EmailCodeOption = "Code per E-Mail senden",
                AuthenticatorAppOption = "Authentifizierungs-App verwenden",
                RecoveryCodeOption = "Wiederherstellungscode verwenden",
                PasskeyOption = "Passkey verwenden",
                TooManyAttemptsError = "Zu viele Versuche. Melden Sie sich später erneut an.",
                ConnectionContinueButton = "Weiter",
                ConnectionContinuePrompt = "Weiter zur Anmeldung.",
                SecurityTitle = "Anmeldesicherheit",
                SecurityPrompt =
                    "Ein zweiter Faktor schützt Ihr Konto, auch wenn jemand Ihr Passwort erfährt.",
                SecurityFactorsTitle = "Ihre zweiten Faktoren",
                SecurityNoFactors = "Sie haben noch keinen zweiten Faktor.",
                SecurityAddTitle = "Zweiten Faktor hinzufügen",
                SecurityAddedLabel = "Hinzugefügt",
                SecurityLastUsedLabel = "Zuletzt verwendet",
                SecurityNeverUsed = "Nie",
                SecuritySuspended =
                    "Nach zu vielen falschen Codes gesperrt. Entfernen Sie ihn und fügen Sie ihn erneut hinzu.",
                SecurityRemoveButton = "Entfernen",
                SecurityEnrolledStatus = "Ihr zweiter Faktor wurde hinzugefügt.",
                SecurityRemovedStatus =
                    "Der zweite Faktor wurde entfernt. Ihre anderen Sitzungen wurden abgemeldet.",
                BackToAccountLink = "Zurück zu Ihrem Konto",
                SecurityConfirmPrompt =
                    "Geben Sie Ihr Passwort ein, um Ihre zweiten Faktoren zu ändern.",
                SecurityConfirmCodePrompt = "Geben Sie einen Code Ihres zweiten Faktors ein.",
                ContinueButton = "Weiter",
                SecurityEnrollPrompt =
                    "Fügen Sie dieses Konto mit dem Einrichtungsschlüssel in Ihrer Authentifizierungs-App hinzu. Geben Sie dann den Code ein, den die App anzeigt.",
                SetupKeyLabel = "Einrichtungsschlüssel",
                SetupUriLabel = "Einrichtungsadresse",
                FactorNameLabel = "Name für diesen zweiten Faktor",
                SecurityEnrollButton = "Hinzufügen",
                AuthenticatorAppName = "Authentifizierungs-App",
                InvalidPasswordError = "Das Passwort ist falsch.",
                InvalidNameErrorFormat = "Geben Sie einen Namen mit höchstens {0} Zeichen ein.",
                EnrollmentEndedError = "Diese Einrichtung ist beendet. Beginnen Sie erneut.",
                TooManyFactorsError =
                    "Entfernen Sie einen zweiten Faktor, bevor Sie einen weiteren hinzufügen.",
                SecondFactorUnavailableError =
                    "Kein zweiter Faktor kann diese Änderung bestätigen. Wenden Sie sich an Ihren Administrator.",
                ConfirmTooManyAttemptsError = "Zu viele Versuche. Versuchen Sie es später erneut.",
                SecondFactorAddedMailSubject = "Ihrem Konto wurde ein zweiter Faktor hinzugefügt",
                SecondFactorAddedMailBodyFormat =
                    "Ihrem Konto wurde dieser zweite Faktor hinzugefügt: {0}.\n\nWenn Sie ihn nicht hinzugefügt haben, ändern Sie Ihr Passwort und wenden Sie sich an Ihren Administrator.",
                SecondFactorRemovedMailSubject =
                    "Ein zweiter Faktor wurde aus Ihrem Konto entfernt",
                SecondFactorRemovedMailBodyFormat =
                    "Dieser zweite Faktor wurde aus Ihrem Konto entfernt: {0}.\n\nWenn Sie ihn nicht entfernt haben, ändern Sie Ihr Passwort und wenden Sie sich an Ihren Administrator.",
                PasskeyName = "Passkey",
                RecoveryCodesName = "Wiederherstellungscodes",
                PasskeyRequiresScript =
                    "Ein Passkey benötigt JavaScript. Aktivieren Sie es in Ihrem Browser oder verwenden Sie einen anderen zweiten Faktor.",
                PasskeyEnrollPrompt =
                    "Erstellen Sie mit Ihrem Gerät oder Sicherheitsschlüssel einen Passkey. Geben Sie ihm dann einen Namen.",
                PasskeyCreateButton = "Passkey erstellen",
                PasskeySignInPrompt =
                    "Verwenden Sie Ihren Passkey, um die Anmeldung abzuschließen.",
                PasskeyUseButton = "Meinen Passkey verwenden",
                InvalidPasskeyError =
                    "Der Passkey wurde nicht akzeptiert. Versuchen Sie es erneut.",
                PasskeyOtherAddress = "Für eine andere Adresse dieses Dienstes registriert",
                SecurityRenameButton = "Umbenennen",
                SecurityRenamedStatus = "Der zweite Faktor wurde umbenannt.",
                RecoveryCodesPrompt =
                    "Bewahren Sie diese Codes sicher auf. Jeder meldet Sie einmal an, wenn Ihre anderen zweiten Faktoren nicht verfügbar sind. Sie werden nicht erneut angezeigt.",
                RecoveryCodesRemainingFormat = "{0} Wiederherstellungscodes übrig",
                RecoveryCodesMissing =
                    "Ihr Konto hat keine Wiederherstellungscodes. Erstellen Sie einen Satz, damit Sie sich anmelden können, wenn Sie Ihren Authenticator verlieren.",
                RecoveryCodesGenerateButton = "Neue Wiederherstellungscodes erstellen",
                RecoveryCodePrompt =
                    "Geben Sie einen Ihrer Wiederherstellungscodes ein, um die Anmeldung abzuschließen.",
                RecoveryCodesMailSubject = "Neue Wiederherstellungscodes für Ihr Konto",
                RecoveryCodesMailBody =
                    "Für Ihr Konto wurde ein neuer Satz Wiederherstellungscodes erstellt, und der Satz davor wurde gelöscht.\n\nWenn Sie ihn nicht erstellt haben, ändern Sie Ihr Passwort und wenden Sie sich an Ihren Administrator.",
                RecoveryCodeUsedMailSubject =
                    "Mit einem Wiederherstellungscode wurde sich bei Ihrem Konto angemeldet",
                RecoveryCodeUsedMailBodyFormat =
                    "Mit einem Wiederherstellungscode wurde sich bei Ihrem Konto angemeldet. {0} Codes sind übrig.\n\nWenn Sie sich nicht angemeldet haben, ändern Sie Ihr Passwort und wenden Sie sich an Ihren Administrator.",
                EnrollRequiredPrompt =
                    "Ihr Konto benötigt einen zweiten Faktor, bevor Sie sich anmelden können. Wählen Sie einen aus, den Sie hinzufügen möchten.",
            }
        );

    /// <summary>
    /// Gets the Spanish locale, <c>es</c>.
    /// </summary>
    public static InteractiveLocale Spanish { get; } =
        new(
            "es",
            new InteractiveMessages
            {
                SignInTitle = "Iniciar sesión",
                UsernameLabel = "Nombre de usuario",
                ConnectionLabel = "Iniciar sesión con",
                PasswordLabel = "Contraseña",
                SignInButton = "Iniciar sesión",
                CancelSignInButton = "Cancelar",
                AuthorizeAccessTitle = "Autorizar acceso",
                ConsentPromptFormat = "{0} solicita acceso a su cuenta. Elija qué permitir:",
                DenyButton = "Denegar",
                AllowButton = "Permitir",
                SignOutTitle = "Cerrar sesión",
                SignOutQuestion = "¿Desea cerrar sesión?",
                StaySignedInButton = "Seguir conectado",
                SignOutButton = "Cerrar sesión",
                AuthorizationErrorTitle = "Error de autorización",
                TooManyRequestsTitle = "Demasiadas solicitudes",
                TooManyRequestsMessage =
                    "Se han recibido demasiadas solicitudes. Espere un minuto y vuelva a intentarlo.",
                InvalidCredentialsError = "El nombre de usuario o la contraseña no son correctos.",
                MissingCredentialsError = "Introduzca un nombre de usuario y una contraseña.",
                ConnectionRequiredError = "Elija una conexión.",
                ConnectionUnavailableError = "Esta conexión no está disponible. Elija otra.",
                AccessDeniedError =
                    "Esta cuenta no puede iniciar sesión. Póngase en contacto con su administrador.",
                SignInFailedError = "No se pudo iniciar sesión. Inténtelo de nuevo.",
                ConnectionFailedError =
                    "El inicio de sesión con el proveedor seleccionado no se completó. Inténtelo de nuevo.",
                SignInExpiredError = "Este inicio de sesión caducó o ya se usó. Vuelva a empezar.",
                ForgotPasswordLink = "¿Ha olvidado su contraseña?",
                PasswordResetStatus =
                    "Su contraseña ha sido restablecida. Inicie sesión con su nueva contraseña.",
                ForgotPasswordTitle = "Restablecer su contraseña",
                ForgotPasswordPrompt =
                    "Introduzca su nombre de usuario. Si su cuenta tiene una dirección de correo verificada, le enviaremos un código.",
                SendCodeButton = "Enviar código",
                ResetPasswordTitle = "Elegir una nueva contraseña",
                ResetPasswordPrompt =
                    "Introduzca el código del correo y elija una nueva contraseña.",
                CodeLabel = "Código",
                NewPasswordLabel = "Nueva contraseña",
                ConfirmPasswordLabel = "Confirmar la nueva contraseña",
                ResetPasswordButton = "Restablecer contraseña",
                SignInCodeTitle = "Revise su correo",
                SignInCodePrompt =
                    "Introduzca el código que enviamos a su dirección de correo para terminar de iniciar sesión.",
                VerifyCodeButton = "Verificar",
                ResendCodeButton = "Enviar un código nuevo",
                CodeSentStatus = "Hemos enviado un código nuevo.",
                InvalidCodeError = "El código es incorrecto o ha caducado.",
                TooManyCodesError =
                    "Se han solicitado demasiados códigos. Inténtelo de nuevo más tarde.",
                PasswordMismatchError = "Las contraseñas no coinciden.",
                PasswordRefusedError = "Elija otra contraseña: esta no cumple los requisitos.",
                NoEmailError = "Esta cuenta no tiene dirección de correo.",
                EmailCodeFailedError = "Algo salió mal. Inténtelo de nuevo.",
                MissingFieldsError = "Complete todos los campos.",
                VerificationMailSubject = "Verifique su dirección de correo",
                VerificationMailBodyFormat =
                    "Su código de verificación es {0}. Caduca en {1} minutos.\n\nSi no solicitó este código, puede ignorar este correo.",
                PasswordResetMailSubject = "Restablezca su contraseña",
                PasswordResetMailBodyFormat =
                    "Su código para restablecer la contraseña es {0}. Caduca en {1} minutos.\n\nSi no solicitó restablecer su contraseña, puede ignorar este correo. Su contraseña no ha cambiado.",
                SignInMailSubject = "Su código de inicio de sesión",
                SignInMailBodyFormat =
                    "Su código de inicio de sesión es {0}. Caduca en {1} minutos.\n\nSi no está iniciando sesión, es posible que otra persona conozca su contraseña. Cámbiela.",
                SecondFactorTitle = "Confirme su identidad",
                SecondFactorCodePrompt =
                    "Introduzca el código de su autenticador para terminar de iniciar sesión.",
                SecondFactorChooserPrompt = "Elija cómo confirmar su identidad.",
                EmailCodeOption = "Enviarme un código por correo",
                AuthenticatorAppOption = "Usar mi aplicación de autenticación",
                RecoveryCodeOption = "Usar un código de recuperación",
                PasskeyOption = "Usar una llave de acceso",
                TooManyAttemptsError = "Demasiados intentos. Vuelva a iniciar sesión más tarde.",
                ConnectionContinueButton = "Continuar",
                ConnectionContinuePrompt = "Continúe para iniciar sesión.",
                SecurityTitle = "Seguridad de inicio de sesión",
                SecurityPrompt =
                    "Un segundo factor protege su cuenta cuando alguien descubre su contraseña.",
                SecurityFactorsTitle = "Sus segundos factores",
                SecurityNoFactors = "Aún no tiene un segundo factor.",
                SecurityAddTitle = "Añadir un segundo factor",
                SecurityAddedLabel = "Añadido",
                SecurityLastUsedLabel = "Último uso",
                SecurityNeverUsed = "Nunca",
                SecuritySuspended =
                    "Suspendido tras demasiados códigos incorrectos. Quítelo y añádalo de nuevo.",
                SecurityRemoveButton = "Quitar",
                SecurityEnrolledStatus = "Se añadió su segundo factor.",
                SecurityRemovedStatus =
                    "Se quitó el segundo factor. Se cerraron sus otras sesiones.",
                BackToAccountLink = "Volver a su cuenta",
                SecurityConfirmPrompt =
                    "Introduzca su contraseña para cambiar sus segundos factores.",
                SecurityConfirmCodePrompt = "Introduzca un código de su segundo factor.",
                ContinueButton = "Continuar",
                SecurityEnrollPrompt =
                    "Añada esta cuenta a su aplicación de autenticación con la clave de configuración. Después introduzca el código que muestra la aplicación.",
                SetupKeyLabel = "Clave de configuración",
                SetupUriLabel = "Dirección de configuración",
                FactorNameLabel = "Nombre para este segundo factor",
                SecurityEnrollButton = "Añadir",
                AuthenticatorAppName = "Aplicación de autenticación",
                InvalidPasswordError = "La contraseña es incorrecta.",
                InvalidNameErrorFormat = "Introduzca un nombre de {0} caracteres como máximo.",
                EnrollmentEndedError = "Esta configuración ha terminado. Empiece de nuevo.",
                TooManyFactorsError = "Quite un segundo factor antes de añadir otro.",
                SecondFactorUnavailableError =
                    "Ningún segundo factor puede confirmar este cambio. Póngase en contacto con su administrador.",
                ConfirmTooManyAttemptsError = "Demasiados intentos. Inténtelo de nuevo más tarde.",
                SecondFactorAddedMailSubject = "Se añadió un segundo factor a su cuenta",
                SecondFactorAddedMailBodyFormat =
                    "Se añadió este segundo factor a su cuenta: {0}.\n\nSi no lo añadió usted, cambie su contraseña y póngase en contacto con su administrador.",
                SecondFactorRemovedMailSubject = "Se quitó un segundo factor de su cuenta",
                SecondFactorRemovedMailBodyFormat =
                    "Se quitó este segundo factor de su cuenta: {0}.\n\nSi no lo quitó usted, cambie su contraseña y póngase en contacto con su administrador.",
                PasskeyName = "Llave de acceso",
                RecoveryCodesName = "Códigos de recuperación",
                PasskeyRequiresScript =
                    "Una llave de acceso necesita JavaScript. Actívelo en su navegador o use otro segundo factor.",
                PasskeyEnrollPrompt =
                    "Cree una llave de acceso con su dispositivo o llave de seguridad. Después, póngale un nombre.",
                PasskeyCreateButton = "Crear una llave de acceso",
                PasskeySignInPrompt = "Use su llave de acceso para terminar de iniciar sesión.",
                PasskeyUseButton = "Usar mi llave de acceso",
                InvalidPasskeyError = "No se aceptó la llave de acceso. Vuelva a intentarlo.",
                PasskeyOtherAddress = "Registrada para otra dirección de este servicio",
                SecurityRenameButton = "Cambiar nombre",
                SecurityRenamedStatus = "Se cambió el nombre del segundo factor.",
                RecoveryCodesPrompt =
                    "Guarde estos códigos en un lugar seguro. Cada uno inicia sesión una vez cuando sus otros segundos factores no están disponibles. No se vuelven a mostrar.",
                RecoveryCodesRemainingFormat = "Quedan {0} códigos de recuperación",
                RecoveryCodesMissing =
                    "Su cuenta no tiene códigos de recuperación. Genere un conjunto para poder iniciar sesión si pierde su autenticador.",
                RecoveryCodesGenerateButton = "Generar nuevos códigos de recuperación",
                RecoveryCodePrompt =
                    "Introduzca uno de sus códigos de recuperación para terminar de iniciar sesión.",
                RecoveryCodesMailSubject = "Nuevos códigos de recuperación para su cuenta",
                RecoveryCodesMailBody =
                    "Se generó un nuevo conjunto de códigos de recuperación para su cuenta y se eliminó el anterior.\n\nSi no lo generó usted, cambie su contraseña y póngase en contacto con su administrador.",
                RecoveryCodeUsedMailSubject =
                    "Se inició sesión en su cuenta con un código de recuperación",
                RecoveryCodeUsedMailBodyFormat =
                    "Se usó un código de recuperación para iniciar sesión en su cuenta. Quedan {0} códigos.\n\nSi no inició sesión usted, cambie su contraseña y póngase en contacto con su administrador.",
                EnrollRequiredPrompt =
                    "Su cuenta necesita un segundo factor antes de que pueda iniciar sesión. Elija uno para añadir.",
            }
        );

    /// <summary>
    /// Gets the French locale, <c>fr</c>.
    /// </summary>
    public static InteractiveLocale French { get; } =
        new(
            "fr",
            new InteractiveMessages
            {
                SignInTitle = "Se connecter",
                UsernameLabel = "Nom d’utilisateur",
                ConnectionLabel = "Se connecter avec",
                PasswordLabel = "Mot de passe",
                SignInButton = "Se connecter",
                CancelSignInButton = "Annuler",
                AuthorizeAccessTitle = "Autoriser l’accès",
                ConsentPromptFormat =
                    "{0} demande l’accès à votre compte. Choisissez ce que vous autorisez :",
                DenyButton = "Refuser",
                AllowButton = "Autoriser",
                SignOutTitle = "Se déconnecter",
                SignOutQuestion = "Voulez-vous vous déconnecter ?",
                StaySignedInButton = "Rester connecté",
                SignOutButton = "Se déconnecter",
                AuthorizationErrorTitle = "Erreur d’autorisation",
                TooManyRequestsTitle = "Trop de requêtes",
                TooManyRequestsMessage =
                    "Trop de requêtes ont été reçues. Patientez une minute, puis réessayez.",
                InvalidCredentialsError = "Le nom d’utilisateur ou le mot de passe est incorrect.",
                MissingCredentialsError = "Saisissez un nom d’utilisateur et un mot de passe.",
                ConnectionRequiredError = "Choisissez une connexion.",
                ConnectionUnavailableError =
                    "Cette connexion n’est pas disponible. Choisissez-en une autre.",
                AccessDeniedError =
                    "Ce compte ne peut pas se connecter. Contactez votre administrateur.",
                SignInFailedError = "La connexion a échoué. Veuillez réessayer.",
                ConnectionFailedError =
                    "La connexion avec le fournisseur choisi n’a pas abouti. Réessayez.",
                SignInExpiredError =
                    "Cette connexion a expiré ou a déjà été utilisée. Recommencez.",
                ForgotPasswordLink = "Mot de passe oublié ?",
                PasswordResetStatus =
                    "Votre mot de passe a été réinitialisé. Connectez-vous avec votre nouveau mot de passe.",
                ForgotPasswordTitle = "Réinitialiser votre mot de passe",
                ForgotPasswordPrompt =
                    "Saisissez votre nom d’utilisateur. Si son compte a une adresse e-mail vérifiée, nous y enverrons un code.",
                SendCodeButton = "Envoyer le code",
                ResetPasswordTitle = "Choisir un nouveau mot de passe",
                ResetPasswordPrompt =
                    "Saisissez le code reçu par e-mail et choisissez un nouveau mot de passe.",
                CodeLabel = "Code",
                NewPasswordLabel = "Nouveau mot de passe",
                ConfirmPasswordLabel = "Confirmer le nouveau mot de passe",
                ResetPasswordButton = "Réinitialiser le mot de passe",
                SignInCodeTitle = "Consultez votre messagerie",
                SignInCodePrompt =
                    "Saisissez le code envoyé à votre adresse e-mail pour terminer la connexion.",
                VerifyCodeButton = "Vérifier",
                ResendCodeButton = "Envoyer un nouveau code",
                CodeSentStatus = "Nous avons envoyé un nouveau code.",
                InvalidCodeError = "Le code est incorrect ou a expiré.",
                TooManyCodesError = "Trop de codes ont été demandés. Réessayez plus tard.",
                PasswordMismatchError = "Les mots de passe ne correspondent pas.",
                PasswordRefusedError =
                    "Choisissez un autre mot de passe : celui-ci ne respecte pas les exigences.",
                NoEmailError = "Ce compte n’a pas d’adresse e-mail.",
                EmailCodeFailedError = "Une erreur s’est produite. Veuillez réessayer.",
                MissingFieldsError = "Remplissez tous les champs.",
                VerificationMailSubject = "Vérifiez votre adresse e-mail",
                VerificationMailBodyFormat =
                    "Votre code de vérification est {0}. Il expire dans {1} minutes.\n\nSi vous n’avez pas demandé ce code, vous pouvez ignorer cet e-mail.",
                PasswordResetMailSubject = "Réinitialisez votre mot de passe",
                PasswordResetMailBodyFormat =
                    "Votre code de réinitialisation du mot de passe est {0}. Il expire dans {1} minutes.\n\nSi vous n’avez pas demandé la réinitialisation de votre mot de passe, vous pouvez ignorer cet e-mail. Votre mot de passe n’a pas changé.",
                SignInMailSubject = "Votre code de connexion",
                SignInMailBodyFormat =
                    "Votre code de connexion est {0}. Il expire dans {1} minutes.\n\nSi vous ne vous connectez pas, quelqu’un d’autre connaît peut-être votre mot de passe. Changez-le.",
                SecondFactorTitle = "Confirmez votre identité",
                SecondFactorCodePrompt =
                    "Saisissez le code de votre authentificateur pour terminer la connexion.",
                SecondFactorChooserPrompt = "Choisissez comment confirmer votre identité.",
                EmailCodeOption = "M’envoyer un code par e-mail",
                AuthenticatorAppOption = "Utiliser mon application d’authentification",
                RecoveryCodeOption = "Utiliser un code de récupération",
                PasskeyOption = "Utiliser une clé d’accès",
                TooManyAttemptsError = "Trop de tentatives. Reconnectez-vous plus tard.",
                ConnectionContinueButton = "Continuer",
                ConnectionContinuePrompt = "Continuez pour vous connecter.",
                SecurityTitle = "Sécurité de connexion",
                SecurityPrompt =
                    "Un second facteur protège votre compte lorsque quelqu’un découvre votre mot de passe.",
                SecurityFactorsTitle = "Vos seconds facteurs",
                SecurityNoFactors = "Vous n’avez pas encore de second facteur.",
                SecurityAddTitle = "Ajouter un second facteur",
                SecurityAddedLabel = "Ajouté",
                SecurityLastUsedLabel = "Dernière utilisation",
                SecurityNeverUsed = "Jamais",
                SecuritySuspended =
                    "Suspendu après trop de codes incorrects. Supprimez-le et ajoutez-le à nouveau.",
                SecurityRemoveButton = "Supprimer",
                SecurityEnrolledStatus = "Votre second facteur a été ajouté.",
                SecurityRemovedStatus =
                    "Le second facteur a été supprimé. Vos autres sessions ont été déconnectées.",
                BackToAccountLink = "Retour à votre compte",
                SecurityConfirmPrompt =
                    "Saisissez votre mot de passe pour modifier vos seconds facteurs.",
                SecurityConfirmCodePrompt = "Saisissez un code de votre second facteur.",
                ContinueButton = "Continuer",
                SecurityEnrollPrompt =
                    "Ajoutez ce compte à votre application d’authentification avec la clé de configuration. Saisissez ensuite le code affiché par l’application.",
                SetupKeyLabel = "Clé de configuration",
                SetupUriLabel = "Adresse de configuration",
                FactorNameLabel = "Nom de ce second facteur",
                SecurityEnrollButton = "Ajouter",
                AuthenticatorAppName = "Application d’authentification",
                InvalidPasswordError = "Le mot de passe est incorrect.",
                InvalidNameErrorFormat = "Saisissez un nom de {0} caractères au maximum.",
                EnrollmentEndedError = "Cette configuration est terminée. Recommencez.",
                TooManyFactorsError = "Supprimez un second facteur avant d’en ajouter un autre.",
                SecondFactorUnavailableError =
                    "Aucun second facteur ne peut confirmer cette modification. Contactez votre administrateur.",
                ConfirmTooManyAttemptsError = "Trop de tentatives. Réessayez plus tard.",
                SecondFactorAddedMailSubject = "Un second facteur a été ajouté à votre compte",
                SecondFactorAddedMailBodyFormat =
                    "Ce second facteur a été ajouté à votre compte : {0}.\n\nSi vous ne l’avez pas ajouté, changez votre mot de passe et contactez votre administrateur.",
                SecondFactorRemovedMailSubject = "Un second facteur a été supprimé de votre compte",
                SecondFactorRemovedMailBodyFormat =
                    "Ce second facteur a été supprimé de votre compte : {0}.\n\nSi vous ne l’avez pas supprimé, changez votre mot de passe et contactez votre administrateur.",
                PasskeyName = "Clé d’accès",
                RecoveryCodesName = "Codes de récupération",
                PasskeyRequiresScript =
                    "Une clé d’accès nécessite JavaScript. Activez-le dans votre navigateur ou utilisez un autre second facteur.",
                PasskeyEnrollPrompt =
                    "Créez une clé d’accès avec votre appareil ou votre clé de sécurité. Donnez-lui ensuite un nom.",
                PasskeyCreateButton = "Créer une clé d’accès",
                PasskeySignInPrompt = "Utilisez votre clé d’accès pour terminer la connexion.",
                PasskeyUseButton = "Utiliser ma clé d’accès",
                InvalidPasskeyError = "La clé d’accès n’a pas été acceptée. Réessayez.",
                PasskeyOtherAddress = "Enregistrée pour une autre adresse de ce service",
                SecurityRenameButton = "Renommer",
                SecurityRenamedStatus = "Le second facteur a été renommé.",
                RecoveryCodesPrompt =
                    "Conservez ces codes en lieu sûr. Chacun vous connecte une fois lorsque vos autres seconds facteurs ne sont pas disponibles. Ils ne sont plus affichés.",
                RecoveryCodesRemainingFormat = "{0} codes de récupération restants",
                RecoveryCodesMissing =
                    "Votre compte n’a pas de codes de récupération. Générez-en une série pour pouvoir vous connecter si vous perdez votre authentificateur.",
                RecoveryCodesGenerateButton = "Générer de nouveaux codes de récupération",
                RecoveryCodePrompt =
                    "Saisissez l’un de vos codes de récupération pour terminer la connexion.",
                RecoveryCodesMailSubject = "Nouveaux codes de récupération pour votre compte",
                RecoveryCodesMailBody =
                    "Une nouvelle série de codes de récupération a été générée pour votre compte, et la série précédente a été supprimée.\n\nSi vous ne l’avez pas générée, changez votre mot de passe et contactez votre administrateur.",
                RecoveryCodeUsedMailSubject =
                    "Un code de récupération a servi à vous connecter à votre compte",
                RecoveryCodeUsedMailBodyFormat =
                    "Un code de récupération a servi à vous connecter à votre compte. Il reste {0} codes.\n\nSi vous ne vous êtes pas connecté, changez votre mot de passe et contactez votre administrateur.",
                EnrollRequiredPrompt =
                    "Votre compte a besoin d’un second facteur avant que vous puissiez vous connecter. Choisissez-en un à ajouter.",
            }
        );

    /// <summary>
    /// Gets every locale the surface ships, in the order it registers them: English first.
    /// </summary>
    public static ImmutableArray<InteractiveLocale> All { get; } =
    [English, German, Spanish, French];
}
