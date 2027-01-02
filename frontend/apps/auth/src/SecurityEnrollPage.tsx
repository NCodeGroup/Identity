import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Link from '@mui/material/Link';
import Stack from '@mui/material/Stack';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { QRCodeSVG } from 'qrcode.react';
import { useRef, useState } from 'react';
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
import { isWebAuthnAvailable, registrationToJson, toCreationOptions } from './webauthn.js';

export type SecurityEnrollPageProps = {
  /** The antiforgery request token echoed from the host-set cookie. */
  readonly antiforgeryToken: string;
  /** What sets the second factor up. */
  readonly setup: ServerSecondFactorSetup;
  /** A human-readable error to show above the form, or `null` when none. */
  readonly errorMessage?: string | null;
  /**
   * The address the form posts to. When omitted it is the security page's enrollment address, and the page shows its
   * back button.
   */
  readonly action?: string | undefined;
};

/**
 * The page that sets a second factor up. For an authenticator app it shows a QR code of the setup address, the same
 * secret as a setup key and a link, and the form that confirms it with a code of the app. The secret never leaves the
 * page, so the QR code is drawn here. It is black on white with its quiet zone whatever the theme is, since many
 * cameras read no inverted code. For a passkey it asks the browser to create one and posts its response.
 */
export function SecurityEnrollPage({
  antiforgeryToken,
  setup,
  errorMessage,
  action,
}: SecurityEnrollPageProps) {
  const error = errorMessage ?? null;
  return setup.webauthnOptions === null ? (
    <TotpEnrollPage
      antiforgeryToken={antiforgeryToken}
      setup={setup}
      errorMessage={error}
      action={action}
    />
  ) : (
    <PasskeyEnrollPage
      antiforgeryToken={antiforgeryToken}
      setup={setup}
      options={setup.webauthnOptions}
      errorMessage={error}
      action={action}
    />
  );
}

function TotpEnrollPage({
  antiforgeryToken,
  setup,
  errorMessage,
  action,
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
        action={action ?? resolveSurfacePath(SECURITY_ENROLL_PATH)}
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

      {action === undefined ? (
        <Button href={resolveSurfacePath(SECURITY_PATH)} variant="text">
          {text.title}
        </Button>
      ) : null}
    </PageCard>
  );
}

function PasskeyEnrollPage({
  antiforgeryToken,
  setup,
  options,
  errorMessage,
  action,
}: SecurityEnrollPageProps & { readonly options: string }) {
  const { messages } = useLocale();
  const text = messages.security;
  const formRef = useRef<HTMLFormElement>(null);
  const codeRef = useRef<HTMLInputElement>(null);
  const [failed, setFailed] = useState(false);
  const isAvailable = isWebAuthnAvailable();

  const create = async () => {
    setFailed(false);
    try {
      const credential = await navigator.credentials.create({
        publicKey: toCreationOptions(options),
      });
      if (!credential || !codeRef.current) {
        setFailed(true);
        return;
      }
      codeRef.current.value = registrationToJson(credential as PublicKeyCredential);
      formRef.current?.submit();
    } catch {
      setFailed(true);
    }
  };

  return (
    <PageCard title={setup.kindName}>
      {errorMessage ? <Alert severity="error">{errorMessage}</Alert> : null}
      {failed ? <Alert severity="error">{text.passkeyFailed}</Alert> : null}
      {!isAvailable ? <Alert severity="warning">{text.passkeyUnsupported}</Alert> : null}

      <Typography variant="body2">{text.passkeyPrompt}</Typography>

      <Stack
        ref={formRef}
        spacing={2}
        component="form"
        method="post"
        action={action ?? resolveSurfacePath(SECURITY_ENROLL_PATH)}
      >
        <HostFields antiforgeryToken={antiforgeryToken} />
        <input type="hidden" name={KIND_FIELD} value={setup.kind} />
        <input type="hidden" name={FLOW_FIELD} value={setup.flow} />
        <input ref={codeRef} type="hidden" name={CODE_FIELD} />
        <TextField
          id="factor-name"
          name={FACTOR_NAME_FIELD}
          label={text.name}
          defaultValue={setup.kindName}
          autoComplete="off"
          fullWidth
          slotProps={{ htmlInput: { maxLength: setup.maxNameLength } }}
        />
        <Button
          id="enroll"
          type="button"
          variant="contained"
          fullWidth
          disabled={!isAvailable}
          onClick={() => void create()}
        >
          {text.passkeyCreate}
        </Button>
      </Stack>

      {action === undefined ? (
        <Button href={resolveSurfacePath(SECURITY_PATH)} variant="text">
          {text.title}
        </Button>
      ) : null}
    </PageCard>
  );
}
