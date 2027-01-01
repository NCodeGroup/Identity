import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Link from '@mui/material/Link';
import Stack from '@mui/material/Stack';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { QRCodeSVG } from 'qrcode.react';
import { HostFields } from './HostFields.js';
import { PageCard } from './PageCard.js';
import { useLocale } from './i18n/LocaleContext.js';
import {
  CODE_FIELD,
  FACTOR_NAME_FIELD,
  FLOW_FIELD,
  KIND_FIELD,
  SECURITY_ENROLL_PATH,
  SECURITY_PATH,
  resolveSurfacePath,
} from './params.js';
import type { ServerSecondFactorSetup } from './secondFactorPage.js';

export type SecurityEnrollPageProps = {
  /** The antiforgery request token echoed from the host-set cookie. */
  readonly antiforgeryToken: string;
  /** What sets the second factor up. */
  readonly setup: ServerSecondFactorSetup;
  /** A human-readable error to show above the form, or `null` when none. */
  readonly errorMessage?: string | null;
};

/**
 * The page that sets an authenticator app up: a QR code of the setup address, the same secret as a setup key and a
 * link, and the form that confirms it with a code of the app. The secret never leaves the page, so the QR code is drawn
 * here. It is black on white with its quiet zone whatever the theme is, since many cameras read no inverted code.
 */
export function SecurityEnrollPage({
  antiforgeryToken,
  setup,
  errorMessage,
}: SecurityEnrollPageProps) {
  const { messages } = useLocale();
  const text = messages.security;
  return (
    <PageCard title={setup.kindName}>
      {errorMessage ? <Alert severity="error">{errorMessage}</Alert> : null}

      <Typography variant="body2">{text.scan}</Typography>
      <Box sx={{ alignSelf: 'center', lineHeight: 0 }}>
        <QRCodeSVG
          value={setup.setupUri}
          title={text.qrCode}
          size={208}
          marginSize={4}
          bgColor="#ffffff"
          fgColor="#000000"
        />
      </Box>

      <Typography variant="body2">{text.enrollPrompt}</Typography>
      <Box>
        <Typography variant="body2" sx={{ color: 'text.secondary' }}>
          {text.setupKey}
        </Typography>
        <Typography id="setup-key" component="code" sx={{ wordBreak: 'break-word' }}>
          {setup.setupKey}
        </Typography>
      </Box>
      <Box>
        <Typography variant="body2" sx={{ color: 'text.secondary' }}>
          {text.setupUri}
        </Typography>
        <Link id="setup-uri" href={setup.setupUri} variant="body2" sx={{ wordBreak: 'break-all' }}>
          {setup.setupUri}
        </Link>
      </Box>

      <Stack
        spacing={2}
        component="form"
        method="post"
        action={resolveSurfacePath(SECURITY_ENROLL_PATH)}
      >
        <HostFields antiforgeryToken={antiforgeryToken} />
        <input type="hidden" name={KIND_FIELD} value={setup.kind} />
        <input type="hidden" name={FLOW_FIELD} value={setup.flow} />
        <TextField
          id="code"
          name={CODE_FIELD}
          label={messages.signInCode.code}
          autoComplete="one-time-code"
          autoFocus
          required
          fullWidth
          slotProps={{ htmlInput: { inputMode: 'numeric' } }}
        />
        <TextField
          id="factor-name"
          name={FACTOR_NAME_FIELD}
          label={text.name}
          defaultValue={setup.kindName}
          autoComplete="off"
          fullWidth
          slotProps={{ htmlInput: { maxLength: setup.maxNameLength } }}
        />
        <Button id="enroll" type="submit" variant="contained" fullWidth>
          {text.enroll}
        </Button>
      </Stack>

      <Button href={resolveSurfacePath(SECURITY_PATH)} variant="text">
        {text.title}
      </Button>
    </PageCard>
  );
}
