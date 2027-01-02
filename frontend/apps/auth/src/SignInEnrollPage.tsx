import Stack from '@mui/material/Stack';
import Typography from '@mui/material/Typography';
import { HostFields } from './HostFields.js';
import { KindButtons } from './KindButtons.js';
import { PageCard } from './PageCard.js';
import { useLocale } from './i18n/LocaleContext.js';
import { LOGIN_ENROLL_PATH, resolveSurfacePath } from './params.js';
import type { ServerSecondFactorKind } from './secondFactorPage.js';
import { isWebAuthnAvailable } from './webauthn.js';

export type SignInEnrollPageProps = {
  /** The antiforgery request token echoed from the host-set cookie. */
  readonly antiforgeryToken: string;
  /** The kinds the end-user can enroll. */
  readonly kinds: readonly ServerSecondFactorKind[];
};

/**
 * The page where an end-user whose sign-in requires a second factor, and who has none, chooses the kind to enroll. It
 * submits as a native HTML form POST to the same path. A passkey is offered only when the browser can create one.
 */
export function SignInEnrollPage({ antiforgeryToken, kinds }: SignInEnrollPageProps) {
  const { messages } = useLocale();
  const text = messages.security;
  const offered = isWebAuthnAvailable() ? kinds : kinds.filter(({ kind }) => kind !== 'passkey');
  return (
    <PageCard title={text.add}>
      <Typography variant="body2">{text.enrollRequiredPrompt}</Typography>
      <Stack
        spacing={2}
        component="form"
        method="post"
        action={resolveSurfacePath(LOGIN_ENROLL_PATH)}
      >
        <HostFields antiforgeryToken={antiforgeryToken} />
        <KindButtons kinds={offered} />
      </Stack>
    </PageCard>
  );
}
