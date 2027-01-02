import { useRef, useState } from 'react';
import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import Stack from '@mui/material/Stack';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { HostFields } from './HostFields.js';
import { KindButtons } from './KindButtons.js';
import { PageCard } from './PageCard.js';
import { useLocale } from './i18n/LocaleContext.js';
import {
  CODE_FIELD,
  PASSWORD_FIELD,
  RETURN_URL_FIELD,
  SECURITY_CONFIRM_PATH,
  SECURITY_PATH,
  resolveSurfacePath,
} from './params.js';
import { writeCarriedValue } from './serverPage.js';
import type { ServerSecondFactorKind } from './secondFactorPage.js';
import { assertionToJson, isWebAuthnAvailable, toRequestOptions } from './webauthn.js';

export type SecurityConfirmPageProps = {
  /** The antiforgery request token echoed from the host-set cookie. */
  readonly antiforgeryToken: string;
  /** The page the end-user continues to once they are confirmed. */
  readonly returnUrl: string;
  /** Whether the page asks for the password. */
  readonly asksForPassword: boolean;
  /** Whether the page asks for the code of a second factor. */
  readonly asksForCode: boolean;
  /** The second factors the end-user can choose from. */
  readonly kinds: readonly ServerSecondFactorKind[];
  /** The assertion options of the passkey the page asks for, as the JSON the browser needs, or `null` for a code. */
  readonly webauthnOptions?: string | null;
  /** A human-readable error to show above the form, or `null` when none. */
  readonly errorMessage?: string | null;
  /** The password the end-user typed or the browser autofilled before the bundle loaded. */
  readonly carriedPassword?: string | undefined;
};

/**
 * The page that confirms the end-user before a change of their second factors: it asks for the password, and then for a
 * second factor the account holds. Each form submits as a native HTML form POST to the same path.
 */
export function SecurityConfirmPage({
  antiforgeryToken,
  returnUrl,
  asksForPassword,
  asksForCode,
  kinds,
  webauthnOptions,
  errorMessage,
  carriedPassword,
}: SecurityConfirmPageProps) {
  const { messages } = useLocale();
  const text = messages.security;
  const action = resolveSurfacePath(SECURITY_CONFIRM_PATH);
  const formRef = useRef<HTMLFormElement>(null);
  const codeRef = useRef<HTMLInputElement>(null);
  const [failed, setFailed] = useState(false);
  const isPasskey = webauthnOptions != null;
  const isAvailable = isWebAuthnAvailable();
  const confirmWithPasskey = async (options: string) => {
    setFailed(false);
    try {
      const credential = await navigator.credentials.get({
        publicKey: toRequestOptions(options),
      });
      if (!credential || !codeRef.current) {
        setFailed(true);
        return;
      }
      codeRef.current.value = assertionToJson(credential as PublicKeyCredential);
      formRef.current?.submit();
    } catch {
      setFailed(true);
    }
  };
  const fields = (
    <>
      <HostFields antiforgeryToken={antiforgeryToken} />
      <input type="hidden" name={RETURN_URL_FIELD} value={returnUrl} />
    </>
  );
  return (
    <PageCard title={messages.secondFactor.title}>
      {errorMessage ? <Alert severity="error">{errorMessage}</Alert> : null}

      {asksForPassword ? (
        <Stack spacing={2} component="form" method="post" action={action}>
          {fields}
          <Typography variant="body2">{text.confirmPrompt}</Typography>
          <TextField
            id="password"
            name={PASSWORD_FIELD}
            type="password"
            label={messages.login.password}
            autoComplete="current-password"
            inputRef={(input: HTMLInputElement | null) => writeCarriedValue(input, carriedPassword)}
            autoFocus
            required
            fullWidth
          />
          <Button id="confirm-password" type="submit" variant="contained" fullWidth>
            {text.continue}
          </Button>
        </Stack>
      ) : null}

      {asksForCode ? (
        <Stack ref={formRef} spacing={2} component="form" method="post" action={action}>
          {fields}
          {failed ? <Alert severity="error">{text.passkeyFailed}</Alert> : null}
          {isPasskey && !isAvailable ? (
            <Alert severity="warning">{text.passkeyUnsupported}</Alert>
          ) : null}
          {isPasskey ? (
            <>
              <Typography variant="body2">{messages.secondFactor.passkeyPrompt}</Typography>
              <input ref={codeRef} type="hidden" name={CODE_FIELD} />
              <Button
                id="confirm-code"
                type="button"
                variant="contained"
                fullWidth
                disabled={!isAvailable}
                onClick={() => void confirmWithPasskey(webauthnOptions)}
              >
                {messages.secondFactor.usePasskey}
              </Button>
            </>
          ) : (
            <>
              <Typography variant="body2">{text.confirmCodePrompt}</Typography>
              <TextField
                id="code"
                name={CODE_FIELD}
                label={messages.signInCode.code}
                autoComplete="one-time-code"
                autoFocus
                required
                fullWidth
              />
              <Button id="confirm-code" type="submit" variant="contained" fullWidth>
                {messages.signInCode.verify}
              </Button>
            </>
          )}
        </Stack>
      ) : null}

      {kinds.length > 0 ? (
        <Stack spacing={2} component="form" method="post" action={action}>
          {fields}
          <Typography variant="body2">{messages.secondFactor.chooserPrompt}</Typography>
          <KindButtons kinds={kinds} />
        </Stack>
      ) : null}

      <Button href={resolveSurfacePath(SECURITY_PATH)} variant="text">
        {text.title}
      </Button>
    </PageCard>
  );
}
