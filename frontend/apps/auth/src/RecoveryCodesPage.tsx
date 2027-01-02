import Button from '@mui/material/Button';
import Typography from '@mui/material/Typography';
import { PageCard } from './PageCard.js';
import { useLocale } from './i18n/LocaleContext.js';
import { SECURITY_PATH, resolveSurfacePath } from './params.js';

export type RecoveryCodesPageProps = {
  /** The name of the kind of second factor, in the language of the page. */
  readonly kindName: string;
  /** The recovery codes the host shows once. */
  readonly codes: readonly string[];
};

/** The page that shows a new set of recovery codes once, and the button back to the security page. */
export function RecoveryCodesPage({ kindName, codes }: RecoveryCodesPageProps) {
  const { messages } = useLocale();
  const text = messages.security;
  return (
    <PageCard title={kindName}>
      <Typography variant="body2">{text.recoveryCodesPrompt}</Typography>
      <Typography
        id="recovery-codes"
        component="ol"
        sx={{ fontFamily: 'monospace', m: 0, pl: 3, wordBreak: 'break-word' }}
      >
        {codes.map((code) => (
          <li key={code}>
            <code>{code}</code>
          </li>
        ))}
      </Typography>

      <Button href={resolveSurfacePath(SECURITY_PATH)} variant="contained">
        {text.title}
      </Button>
    </PageCard>
  );
}
