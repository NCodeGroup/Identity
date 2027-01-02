/**
 * The text of every surface the bundle renders, in one locale. A catalog is a plain object typed by this shape, so a
 * locale that misses a message fails the type-check rather than rendering an empty string; a sentence that places a
 * value is a function, so each language orders its words itself (ADR-1402).
 *
 * The pages the host renders before the bundle mounts carry the same wording for each shipped locale in
 * `InteractiveLocales` (`src/NCode.Identity.OpenId.Authentication.Interactive/InteractiveLocales.cs`), so the first
 * paint and the mounted page read the same. A change to a page's wording in a shipped locale is made in both: the
 * host's `InteractiveLocalesTests` reads these catalogs and fails when a catalog lacks a message both sides word. The
 * names of the kinds of second factor are in no catalog: the host writes them into the page, in the page's language,
 * and the bundle shows them as they are, so a kind a host registers needs no message here.
 */
export type Messages = {
  readonly login: {
    readonly title: string;
    readonly titleFor: (productName: string) => string;
    readonly username: string;
    readonly password: string;
    readonly connection: string;
    readonly submit: string;
    /** The login page's cancel button, which declines the authorization request the sign-in serves. */
    readonly cancel: string;
    readonly forgotPassword: string;
    readonly passwordReset: string;
  };
  /** The messages the login page shows for the `error` codes the host redirects back with. */
  readonly loginErrors: {
    readonly invalidCredentials: string;
    readonly invalidRequest: string;
    readonly connectionRequired: string;
    readonly connectionUnavailable: string;
    readonly connectionFailed: string;
    readonly accessDenied: string;
    readonly fallback: string;
  };
  readonly consent: {
    readonly title: string;
    readonly anApplication: string;
    readonly prompt: (appName: string) => string;
    readonly deny: string;
    readonly allow: string;
  };
  readonly logoutConfirm: {
    readonly title: string;
    readonly question: string;
    readonly questionFor: (productName: string) => string;
    readonly stay: string;
    readonly signOut: string;
  };
  readonly authorizationError: {
    readonly title: string;
  };
  readonly account: {
    readonly title: string;
    readonly titleFor: (productName: string) => string;
    readonly signedInAs: string;
    readonly subject: string;
    readonly signedInAt: string;
    readonly methods: string;
    readonly identityProvider: string;
    readonly session: string;
    readonly loading: string;
    readonly signOut: string;
    readonly manageSessions: string;
    readonly changePassword: string;
    readonly verifyEmail: string;
  };
  readonly sessions: {
    readonly title: string;
    readonly titleFor: (productName: string) => string;
    readonly loading: string;
    readonly empty: string;
    readonly unknownDevice: string;
    readonly thisDevice: string;
    readonly signOut: string;
    readonly ipAddress: string;
    readonly lastActive: string;
    readonly signedIn: string;
    readonly signOutOthers: string;
    readonly signOutAll: string;
    readonly back: string;
  };
  readonly applications: {
    readonly title: string;
    readonly titleFor: (productName: string) => string;
    readonly loading: string;
    readonly empty: string;
    readonly revoke: string;
    readonly back: string;
  };
  readonly password: {
    readonly title: string;
    readonly titleFor: (productName: string) => string;
    readonly changed: string;
    readonly current: string;
    readonly next: string;
    readonly nextHelp: string;
    readonly confirm: string;
    readonly submit: string;
    readonly back: string;
  };
  /** The messages the change-password page shows for the `error` codes the host redirects back with. */
  readonly passwordErrors: {
    readonly invalidRequest: string;
    readonly passwordMismatch: string;
    readonly invalidCurrentPassword: string;
    readonly notSupported: string;
    readonly passwordTooShort: string;
    readonly passwordTooLong: string;
    readonly passwordBlocklisted: string;
    readonly fallback: string;
  };
  readonly forgotPassword: {
    readonly title: string;
    readonly prompt: string;
    readonly submit: string;
  };
  readonly resetPassword: {
    readonly title: string;
    readonly prompt: string;
    readonly code: string;
    readonly newPassword: string;
    readonly confirmPassword: string;
    readonly submit: string;
  };
  readonly signInCode: {
    readonly title: string;
    readonly prompt: string;
    readonly code: string;
    readonly verify: string;
    readonly resend: string;
    readonly sent: string;
  };
  readonly secondFactor: {
    readonly title: string;
    readonly codePrompt: string;
    readonly chooserPrompt: string;
    readonly tooManyAttempts: string;
    readonly passkeyPrompt: string;
    readonly usePasskey: string;
    readonly recoveryCodePrompt: string;
  };
  /** The messages the email-code pages show for the `error` codes the host redirects back with. */
  readonly emailCodeErrors: {
    readonly invalidCode: string;
    readonly tooManyCodes: string;
    readonly passwordMismatch: string;
    readonly passwordRefused: string;
    readonly noEmail: string;
    readonly alreadyVerified: string;
    readonly missingFields: string;
    readonly fallback: string;
  };
  readonly email: {
    readonly title: string;
    readonly titleFor: (productName: string) => string;
    readonly address: string;
    readonly verified: string;
    readonly unverified: string;
    readonly sendCode: string;
    readonly codePrompt: string;
    readonly code: string;
    readonly verify: string;
    readonly verifiedStatus: string;
    readonly unavailable: string;
    readonly loading: string;
    readonly back: string;
  };
  readonly security: {
    readonly title: string;
    readonly titleFor: (productName: string) => string;
    readonly prompt: string;
    readonly factors: string;
    readonly empty: string;
    readonly add: string;
    readonly added: string;
    readonly lastUsed: string;
    readonly neverUsed: string;
    readonly suspended: string;
    readonly remove: string;
    readonly enrolled: string;
    readonly removed: string;
    readonly back: string;
    readonly confirmPrompt: string;
    readonly confirmCodePrompt: string;
    readonly continue: string;
    readonly enrollPrompt: string;
    readonly setupKey: string;
    readonly setupUri: string;
    readonly name: string;
    readonly enroll: string;
    readonly loading: string;
    /** The sentence above the QR code, which only the bundle draws. */
    readonly scan: string;
    /** The text that stands for the QR code for an end-user who can't see it. */
    readonly qrCode: string;
    readonly passkeyPrompt: string;
    readonly passkeyCreate: string;
    readonly passkeyRequiresScript: string;
    readonly passkeyUnsupported: string;
    readonly passkeyFailed: string;
    readonly otherAddress: string;
    readonly rename: string;
    readonly renamed: string;
    readonly recoveryCodesPrompt: string;
    readonly recoveryCodesRemaining: (count: number) => string;
    readonly recoveryCodesMissing: string;
    readonly recoveryCodesGenerate: string;
    readonly enrollRequiredPrompt: string;
  };
  /** The messages the security pages show for the `error` codes the host redirects back with. */
  readonly securityErrors: {
    readonly invalidPassword: string;
    /** The message of a refused name, given the number of characters a name has at most. */
    readonly invalidNameFor: (maxLength: number) => string;
    readonly enrollmentEnded: string;
    readonly tooManyFactors: string;
    readonly unavailable: string;
    readonly tooManyAttempts: string;
  };
  /** The banner of a tenant that is not a production one, given the environment's label. */
  readonly environmentBanner: (label: string) => string;
};
