import { useRef, useState } from 'react';
import Alert from '@mui/material/Alert';
import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import CardContent from '@mui/material/CardContent';
import Stack from '@mui/material/Stack';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { TenantCard } from '@ncodegroup/identity-ui';
import { useLocale } from './i18n/LocaleContext.js';
import {
  ACTION_FIELD,
  ANTIFORGERY_FIELD,
  CODE_FIELD,
  LOGIN_CODE_PATH,
  resolveSurfacePath,
} from './params.js';
import { assertionToJson, isWebAuthnAvailable, toRequestOptions } from './webauthn.js';

export type SignInCodePageProps = {
  /** The antiforgery request token echoed from the host-set cookie. */
  readonly antiforgeryToken: string;
  /** A human-readable error to show above the form, or `null` when none. */
  readonly errorMessage?: string | null;
  /** Whether the host just mailed a new code, which the page confirms above the form. */
  readonly sent?: boolean;
  /** Whether the host mails the code, so the page can ask for another. */
  readonly isDelivered: boolean;
  /** The address of the page with the account's other second factors, or `null` when it has none. */
  readonly otherKindsHref: string | null;
  /** The kind of the second factor the page asks for, or `null` when it asks for the mailed code. */
  readonly kind?: string | null;
  /** The assertion options of the passkey the page asks for, as the JSON the browser needs, or `null` for a code. */
  readonly webauthnOptions?: string | null;
};

/**
 * The sign-in code page, where an end-user whose password is verified presents the code mailed to the account's address
 * or the code of a second factor they hold, such as an authenticator app. It submits as a native HTML form POST to the
 * same path carrying the antiforgery token; the `verify` action checks the code and completes the sign-in, and the
 * `resend` action, which skips the form's validation, mails a new code. The stable element ids (`code`, `verify`,
 * `resend`) are the automation contract, the same ids the host's page writes.
 */
export function SignInCodePage({
  antiforgeryToken,
  errorMessage,
  sent,
  isDelivered,
  otherKindsHref,
  kind,
  webauthnOptions,
}: SignInCodePageProps) {
  const { messages } = useLocale();
  const text = messages.signInCode;
  const formRef = useRef<HTMLFormElement>(null);
  const codeRef = useRef<HTMLInputElement>(null);
  const [failed, setFailed] = useState(false);
  const isPasskey = webauthnOptions != null;
  const isAvailable = isWebAuthnAvailable();
  const isRecoveryCode = kind === 'recovery_code';
  let prompt = isDelivered ? text.prompt : messages.secondFactor.codePrompt;
  if (isPasskey) {
    prompt = messages.secondFactor.passkeyPrompt;
  } else if (isRecoveryCode) {
    prompt = messages.secondFactor.recoveryCodePrompt;
  }

  const sign = async (options: string) => {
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
  return (
    <Box
      sx={{
        minHeight: '100vh',
        display: 'flex',
        alignItems: 'center',
        justifyContent: 'center',
        p: 2,
      }}
    >
      <TenantCard maxWidth={400}>
        <CardContent>
          <Stack
            ref={formRef}
            spacing={3}
            component="form"
            method="post"
            action={resolveSurfacePath(LOGIN_CODE_PATH)}
          >
            <Typography variant="h5" component="h1">
              {isDelivered ? text.title : messages.secondFactor.title}
            </Typography>

            {sent ? <Alert severity="success">{text.sent}</Alert> : null}

            {errorMessage ? <Alert severity="error">{errorMessage}</Alert> : null}

            {failed ? <Alert severity="error">{messages.security.passkeyFailed}</Alert> : null}

            {isPasskey && !isAvailable ? (
              <Alert severity="warning">{messages.security.passkeyUnsupported}</Alert>
            ) : null}

            <input type="hidden" name={ANTIFORGERY_FIELD} value={antiforgeryToken} />

            <Typography variant="body2">{prompt}</Typography>

            {isPasskey ? (
              <>
                <input type="hidden" name={ACTION_FIELD} value="verify" />
                <input ref={codeRef} type="hidden" name={CODE_FIELD} />
                <Button
                  id="verify"
                  type="button"
                  variant="contained"
                  fullWidth
                  disabled={!isAvailable}
                  onClick={() => void sign(webauthnOptions)}
                >
                  {messages.secondFactor.usePasskey}
                </Button>
              </>
            ) : (
              <>
                <TextField
                  id="code"
                  name={CODE_FIELD}
                  label={text.code}
                  autoComplete={isRecoveryCode ? 'off' : 'one-time-code'}
                  autoFocus
                  required
                  fullWidth
                  slotProps={isRecoveryCode ? undefined : { htmlInput: { inputMode: 'numeric' } }}
                />

                <Button
                  id="verify"
                  name={ACTION_FIELD}
                  value="verify"
                  type="submit"
                  variant="contained"
                  fullWidth
                >
                  {text.verify}
                </Button>
              </>
            )}
            {isDelivered && !isPasskey && !isRecoveryCode ? (
              <Button
                id="resend"
                name={ACTION_FIELD}
                value="resend"
                type="submit"
                variant="text"
                formNoValidate
                fullWidth
              >
                {text.resend}
              </Button>
            ) : null}
            {otherKindsHref ? (
              <Button id="other-kinds" href={otherKindsHref} variant="text">
                {messages.secondFactor.chooserPrompt}
              </Button>
            ) : null}
          </Stack>
        </CardContent>
      </TenantCard>
    </Box>
  );
}
