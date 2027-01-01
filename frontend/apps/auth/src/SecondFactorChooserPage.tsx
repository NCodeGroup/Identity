import Stack from '@mui/material/Stack';
import Typography from '@mui/material/Typography';
import { HostFields } from './HostFields.js';
import { KindButtons } from './KindButtons.js';
import { PageCard } from './PageCard.js';
import { useLocale } from './i18n/LocaleContext.js';
import { LOGIN_SECOND_FACTOR_PATH, resolveSurfacePath } from './params.js';
import type { ServerSecondFactorKind } from './secondFactorPage.js';

export type SecondFactorChooserPageProps = {
  /** The antiforgery request token echoed from the host-set cookie. */
  readonly antiforgeryToken: string;
  /** The kinds the account can complete the sign-in with. */
  readonly kinds: readonly ServerSecondFactorKind[];
};

/**
 * The page where an end-user whose password is verified chooses the second factor that completes the sign-in. It
 * submits as a native HTML form POST to the same path.
 */
export function SecondFactorChooserPage({ antiforgeryToken, kinds }: SecondFactorChooserPageProps) {
  const { messages } = useLocale();
  const text = messages.secondFactor;
  return (
    <PageCard title={text.title}>
      <Typography variant="body2">{text.chooserPrompt}</Typography>
      <Stack
        spacing={2}
        component="form"
        method="post"
        action={resolveSurfacePath(LOGIN_SECOND_FACTOR_PATH)}
      >
        <HostFields antiforgeryToken={antiforgeryToken} />
        <KindButtons kinds={kinds} />
      </Stack>
    </PageCard>
  );
}
