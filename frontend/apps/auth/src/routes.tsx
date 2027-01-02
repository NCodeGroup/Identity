import { lazy, Suspense, type ReactElement } from 'react';
import type { BrandingConfig } from '@ncodegroup/identity-config';
import { Waiting } from '@ncodegroup/identity-ui';
import { AuthorizationErrorPage } from './AuthorizationErrorPage.js';
import { ConsentForm } from './ConsentForm.js';
import { LoginForm } from './LoginForm.js';
import { LogoutConfirmPage } from './LogoutConfirmPage.js';
import { AccountPage } from './AccountPage.js';
import { AuthorizedAppsPage } from './AuthorizedAppsPage.js';
import { EmailPage } from './EmailPage.js';
import { ForgotPasswordPage } from './ForgotPasswordPage.js';
import { PasswordPage } from './PasswordPage.js';
import { RecoveryCodesPage } from './RecoveryCodesPage.js';
import { ResetPasswordPage } from './ResetPasswordPage.js';
import { SecondFactorChooserPage } from './SecondFactorChooserPage.js';
import { SecurityConfirmPage } from './SecurityConfirmPage.js';
import { SecurityPage } from './SecurityPage.js';
import { SessionsPage } from './SessionsPage.js';
import { SignInCodePage } from './SignInCodePage.js';
import { SignInEnrollPage } from './SignInEnrollPage.js';
import {
  describeEmailCodeError,
  describeEnrollError,
  describePasswordError,
  describeSecurityError,
  isAccountPath,
  isApplicationsPath,
  isConsentPath,
  isEmailPath,
  isLoginCodePath,
  isLoginEnrollPath,
  isLoginEnrollSetupPath,
  isLoginSecondFactorPath,
  isLogoutConfirmPath,
  isPasswordForgotPath,
  isPasswordPath,
  isPasswordResetPath,
  isSecurityConfirmPath,
  isSecurityEnrollPath,
  isSecurityPath,
  isSessionsPath,
  LOGIN_ENROLL_SETUP_PATH,
  resolveSurfacePath,
  SECURITY_ENROLL_BEGIN_ACTION,
} from './params.js';
import { EMPTY_SERVER_PAGE, type ServerPage } from './serverPage.js';
import type { Messages } from './i18n/messages.js';

// The one page that draws a QR code is its own chunk, so no other page loads the library that draws it (ADR-1151).
const SecurityEnrollPage = lazy(() =>
  import('./SecurityEnrollPage.js').then((m) => ({ default: m.SecurityEnrollPage })),
);

/** The per-request inputs the interactive surfaces render against, derived from the environment. */
export type RouteContext = {
  readonly pathname: string;
  readonly returnUrl: string;
  readonly antiforgeryToken: string;
  readonly errorMessage?: string | null;
  /** The raw `error` query code, which each surface maps to its own message. */
  readonly errorCode?: string | null;
  /** The `status` query value a surface reports a completed operation with. */
  readonly status?: string | null;
  /** The `flow` query value, the handle of the email-code flow a surface continues. */
  readonly flow?: string | null;
  /** The tenant's branding; its display name titles the surfaces that present the tenant. */
  readonly branding?: BrandingConfig;
  /** The state of the page the host rendered: typed values, focus, cleared scopes and any authorization error. */
  readonly serverPage?: ServerPage;
  /** The catalog that renders the page, which maps the error codes a surface reads back to its messages. */
  readonly messages: Messages;
};

type Route = {
  readonly match: (pathname: string) => boolean;
  readonly render: (context: RouteContext) => ReactElement;
};

/**
 * The tenant's display name as the product name of a surface that presents the tenant. The consent page names the
 * requesting application instead, so it never receives it.
 */
function productNameOf(branding: BrandingConfig | undefined): { productName?: string } {
  return branding?.displayName ? { productName: branding.displayName } : {};
}

/**
 * The page that sets a second factor up, which posts to the given address, or to the security page's when none is
 * given. The host writes the setup into every page it serves here, so a page without one is no enrollment.
 */
function renderEnroll(context: RouteContext, action?: string): ReactElement {
  const { antiforgeryToken, errorCode, messages, serverPage = EMPTY_SERVER_PAGE } = context;
  const { setup } = serverPage.secondFactor;
  return setup ? (
    <Suspense fallback={<Waiting testId="security-loading">{messages.security.loading}</Waiting>}>
      <SecurityEnrollPage
        antiforgeryToken={antiforgeryToken}
        setup={setup}
        errorMessage={describeEnrollError(errorCode ?? null, messages, setup.maxNameLength)}
        action={action}
      />
    </Suspense>
  ) : (
    renderLogin(context)
  );
}

/**
 * The declarative surface table, resolved top-to-bottom. Adding a surface is a single entry; the login surface is the
 * fallback, since the OP's challenge redirects to a surface path and any unmatched path should still present a login.
 */
const ROUTES: readonly Route[] = [
  {
    match: isLogoutConfirmPath,
    render: ({ returnUrl, antiforgeryToken, branding }) => (
      <LogoutConfirmPage
        returnUrl={returnUrl}
        antiforgeryToken={antiforgeryToken}
        {...productNameOf(branding)}
      />
    ),
  },
  {
    match: isPasswordForgotPath,
    render: ({
      returnUrl,
      antiforgeryToken,
      errorCode,
      messages,
      serverPage = EMPTY_SERVER_PAGE,
    }) => (
      <ForgotPasswordPage
        returnUrl={returnUrl}
        antiforgeryToken={antiforgeryToken}
        errorMessage={describeEmailCodeError(errorCode ?? null, messages)}
        connections={serverPage.connections}
        selectedConnection={serverPage.selectedConnection}
      />
    ),
  },
  {
    match: isPasswordResetPath,
    render: ({ returnUrl, antiforgeryToken, flow, errorCode, messages }) => (
      <ResetPasswordPage
        returnUrl={returnUrl}
        antiforgeryToken={antiforgeryToken}
        flow={flow ?? ''}
        errorMessage={describeEmailCodeError(errorCode ?? null, messages)}
      />
    ),
  },
  {
    match: isLoginCodePath,
    render: ({ antiforgeryToken, errorCode, status, messages, serverPage = EMPTY_SERVER_PAGE }) => (
      <SignInCodePage
        antiforgeryToken={antiforgeryToken}
        errorMessage={describeEmailCodeError(errorCode ?? null, messages)}
        sent={status === 'sent'}
        isDelivered={serverPage.secondFactor.isDelivered}
        otherKindsHref={serverPage.secondFactor.otherKindsHref}
        kind={serverPage.secondFactor.kind}
        webauthnOptions={serverPage.secondFactor.webauthnOptions}
      />
    ),
  },
  {
    match: isLoginSecondFactorPath,
    render: ({ antiforgeryToken, serverPage = EMPTY_SERVER_PAGE }) => (
      <SecondFactorChooserPage
        antiforgeryToken={antiforgeryToken}
        kinds={serverPage.secondFactor.kinds}
      />
    ),
  },
  {
    match: isSecurityConfirmPath,
    render: ({ antiforgeryToken, errorCode, messages, serverPage = EMPTY_SERVER_PAGE }) => (
      <SecurityConfirmPage
        returnUrl={serverPage.secondFactor.returnUrl}
        antiforgeryToken={antiforgeryToken}
        asksForPassword={serverPage.secondFactor.asksForPassword}
        asksForCode={serverPage.secondFactor.asksForCode}
        kinds={serverPage.secondFactor.kinds}
        webauthnOptions={serverPage.secondFactor.webauthnOptions}
        errorMessage={describeSecurityError(errorCode ?? null, messages)}
        carriedPassword={serverPage.fieldValues.password}
      />
    ),
  },
  {
    // The host shows a new set of recovery codes in the response to the post that begins the enrollment.
    match: (pathname) =>
      pathname.replace(/\/+$/, '') === resolveSurfacePath(SECURITY_ENROLL_BEGIN_ACTION),
    render: (context) => {
      const { recoveryCodes, recoveryCodesKindName } = (context.serverPage ?? EMPTY_SERVER_PAGE)
        .secondFactor;
      return recoveryCodes.length > 0 ? (
        <RecoveryCodesPage kindName={recoveryCodesKindName} codes={recoveryCodes} />
      ) : (
        renderLogin(context)
      );
    },
  },
  {
    match: isLoginEnrollPath,
    render: ({ antiforgeryToken, serverPage = EMPTY_SERVER_PAGE }) => (
      <SignInEnrollPage antiforgeryToken={antiforgeryToken} kinds={serverPage.secondFactor.kinds} />
    ),
  },
  {
    match: isLoginEnrollSetupPath,
    render: (context) => renderEnroll(context, resolveSurfacePath(LOGIN_ENROLL_SETUP_PATH)),
  },
  {
    match: isSecurityEnrollPath,
    render: (context) => renderEnroll(context),
  },
  {
    match: isSecurityPath,
    render: ({
      antiforgeryToken,
      branding,
      errorCode,
      status,
      messages,
      serverPage = EMPTY_SERVER_PAGE,
    }) => (
      <SecurityPage
        antiforgeryToken={antiforgeryToken}
        factors={serverPage.secondFactor.factors}
        kinds={serverPage.secondFactor.kinds}
        maxNameLength={serverPage.secondFactor.renameMaxNameLength}
        isMissingRecoveryCodes={serverPage.secondFactor.isMissingRecoveryCodes}
        status={status ?? null}
        errorMessage={describeEnrollError(
          errorCode ?? null,
          messages,
          serverPage.secondFactor.renameMaxNameLength,
        )}
        {...productNameOf(branding)}
      />
    ),
  },
  {
    match: isEmailPath,
    render: ({ antiforgeryToken, branding, errorCode, flow, status, messages }) => (
      <EmailPage
        antiforgeryToken={antiforgeryToken}
        flow={flow ?? null}
        status={status ?? null}
        errorMessage={describeEmailCodeError(errorCode ?? null, messages)}
        {...productNameOf(branding)}
      />
    ),
  },
  {
    match: isPasswordPath,
    render: ({ antiforgeryToken, branding, errorCode, status, messages }) => (
      <PasswordPage
        antiforgeryToken={antiforgeryToken}
        errorMessage={describePasswordError(errorCode ?? null, messages)}
        changed={status === 'changed'}
        {...productNameOf(branding)}
      />
    ),
  },
  {
    match: isSessionsPath,
    render: ({ antiforgeryToken, branding }) => (
      <SessionsPage antiforgeryToken={antiforgeryToken} {...productNameOf(branding)} />
    ),
  },
  {
    match: isApplicationsPath,
    render: ({ antiforgeryToken, branding }) => (
      <AuthorizedAppsPage antiforgeryToken={antiforgeryToken} {...productNameOf(branding)} />
    ),
  },
  {
    match: isAccountPath,
    render: ({ antiforgeryToken, branding }) => (
      <AccountPage antiforgeryToken={antiforgeryToken} {...productNameOf(branding)} />
    ),
  },
  {
    match: isConsentPath,
    render: ({ returnUrl, antiforgeryToken, serverPage = EMPTY_SERVER_PAGE }) => (
      <ConsentForm
        returnUrl={returnUrl}
        antiforgeryToken={antiforgeryToken}
        clearedScopes={serverPage.clearedScopes}
      />
    ),
  },
];

function renderLogin({
  returnUrl,
  antiforgeryToken,
  errorMessage,
  status,
  messages,
  branding,
  serverPage = EMPTY_SERVER_PAGE,
}: RouteContext): ReactElement {
  return (
    <LoginForm
      returnUrl={returnUrl}
      antiforgeryToken={antiforgeryToken}
      {...(errorMessage ? { errorMessage } : {})}
      {...(status === 'password_reset' ? { statusMessage: messages.login.passwordReset } : {})}
      forgotPasswordHref={serverPage.forgotPasswordHref}
      {...productNameOf(branding)}
      carriedValues={serverPage.fieldValues}
      focusedFieldId={serverPage.focusedFieldId}
      connections={serverPage.connections}
      selectedConnection={serverPage.selectedConnection}
      redirectConnections={serverPage.redirectConnections}
    />
  );
}

/** Resolves the interactive surface for the given request context (login is the fallback). */
export function resolveRoute(context: RouteContext): ReactElement {
  // The error page is served at the protocol endpoint, outside the surface's paths, so the page the host rendered
  // selects it, not the path (ADR-1253).
  const authorizationError = context.serverPage?.authorizationError;
  if (authorizationError) {
    return (
      <AuthorizationErrorPage
        code={authorizationError.code}
        description={authorizationError.description}
      />
    );
  }

  const route = ROUTES.find((candidate) => candidate.match(context.pathname));
  return route ? route.render(context) : renderLogin(context);
}
