import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import Divider from '@mui/material/Divider';
import Stack from '@mui/material/Stack';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { HostFields } from './HostFields.js';
import { KindButtons } from './KindButtons.js';
import { PageCard } from './PageCard.js';
import { useLocale } from './i18n/LocaleContext.js';
import {
  ACCOUNT_PATH,
  CREDENTIAL_ID_FIELD,
  FACTOR_NAME_FIELD,
  SECURITY_ENROLL_BEGIN_ACTION,
  SECURITY_REMOVE_ACTION,
  SECURITY_RENAME_PATH,
  resolveSurfacePath,
} from './params.js';
import type { ServerSecondFactor, ServerSecondFactorKind } from './secondFactorPage.js';

export type SecurityPageProps = {
  /** The antiforgery request token echoed from the host-set cookie. */
  readonly antiforgeryToken: string;
  /** The second factors the end-user holds. */
  readonly factors: readonly ServerSecondFactor[];
  /** The kinds the end-user can add a second factor of. */
  readonly kinds: readonly ServerSecondFactorKind[];
  /** The number of characters a second factor's name has at most, which the rename field enforces. */
  readonly maxNameLength: number;
  /** Whether the account holds no recovery codes, so the page points to them. */
  readonly isMissingRecoveryCodes?: boolean;
  /** The `status` query value, which reports a completed change. */
  readonly status?: string | null;
  /** A human-readable error to show above the list, or `null` when none. */
  readonly errorMessage?: string | null;
  /** The product/tenant display name shown in the heading. */
  readonly productName?: string;
};

/**
 * The self-service security page, where the end-user lists, adds and removes their second factors. Every change submits
 * as a native HTML form POST carrying the antiforgery token; the host asks for the password, and for a second factor
 * the account holds, before it makes one.
 */
export function SecurityPage({
  antiforgeryToken,
  factors,
  kinds,
  maxNameLength,
  isMissingRecoveryCodes,
  status,
  errorMessage,
  productName,
}: SecurityPageProps) {
  const { messages } = useLocale();
  const text = messages.security;
  return (
    <PageCard title={productName ? text.titleFor(productName) : text.title}>
      {status === 'enrolled' ? <Alert severity="success">{text.enrolled}</Alert> : null}
      {status === 'renamed' ? <Alert severity="success">{text.renamed}</Alert> : null}
      {status === 'removed' ? <Alert severity="success">{text.removed}</Alert> : null}
      {errorMessage ? <Alert severity="error">{errorMessage}</Alert> : null}

      <Typography variant="body2">{text.prompt}</Typography>

      <Typography variant="h6" component="h2">
        {text.factors}
      </Typography>
      {factors.length === 0 ? (
        <Typography id="no-second-factors" sx={{ color: 'text.secondary' }}>
          {text.empty}
        </Typography>
      ) : (
        <Stack
          id="second-factors"
          component="ul"
          spacing={2}
          divider={<Divider component="li" aria-hidden />}
          sx={{ listStyle: 'none', m: 0, p: 0 }}
        >
          {factors.map((factor) => (
            <FactorItem
              key={factor.credentialId}
              factor={factor}
              maxNameLength={maxNameLength}
              antiforgeryToken={antiforgeryToken}
            />
          ))}
        </Stack>
      )}

      {isMissingRecoveryCodes ? (
        <Typography id="recovery-codes-missing" variant="body2">
          {text.recoveryCodesMissing}
        </Typography>
      ) : null}

      {kinds.length > 0 ? (
        <Stack
          id="add-second-factor"
          spacing={2}
          component="form"
          method="post"
          action={resolveSurfacePath(SECURITY_ENROLL_BEGIN_ACTION)}
        >
          <Typography variant="h6" component="h2">
            {text.add}
          </Typography>
          <HostFields antiforgeryToken={antiforgeryToken} />
          <KindButtons kinds={kinds} />
        </Stack>
      ) : null}

      <Button href={resolveSurfacePath(ACCOUNT_PATH)} variant="text">
        {text.back}
      </Button>
    </PageCard>
  );
}

function FactorItem({
  factor,
  maxNameLength,
  antiforgeryToken,
}: {
  readonly factor: ServerSecondFactor;
  readonly maxNameLength: number;
  readonly antiforgeryToken: string;
}) {
  const { locale, messages } = useLocale();
  const text = messages.security;
  const format = (moment: string) => new Date(moment).toLocaleString(locale);
  return (
    <Stack component="li" spacing={1}>
      <Typography sx={{ wordBreak: 'break-word' }}>
        <strong>{factor.name}</strong> · {factor.kindName}
      </Typography>
      {factor.addedWhen ? (
        <Typography variant="body2" sx={{ color: 'text.secondary' }}>
          {text.added}: {format(factor.addedWhen)}
        </Typography>
      ) : null}
      <Typography variant="body2" sx={{ color: 'text.secondary' }}>
        {text.lastUsed}: {factor.lastUsedWhen ? format(factor.lastUsedWhen) : text.neverUsed}
      </Typography>
      {factor.remainingCodes !== null ? (
        <Typography variant="body2" sx={{ color: 'text.secondary' }}>
          {text.recoveryCodesRemaining(factor.remainingCodes)}
        </Typography>
      ) : null}
      {factor.isSuspended ? <Alert severity="warning">{text.suspended}</Alert> : null}
      {factor.isRegisteredElsewhere ? (
        <Typography variant="body2" sx={{ color: 'text.secondary' }}>
          {text.otherAddress}
        </Typography>
      ) : null}
      <Stack
        component="form"
        method="post"
        direction="row"
        spacing={1}
        action={resolveSurfacePath(SECURITY_RENAME_PATH)}
      >
        <HostFields antiforgeryToken={antiforgeryToken} />
        <input type="hidden" name={CREDENTIAL_ID_FIELD} value={factor.credentialId} />
        <TextField
          name={FACTOR_NAME_FIELD}
          defaultValue={factor.name}
          size="small"
          autoComplete="off"
          slotProps={{
            htmlInput: { maxLength: maxNameLength, 'aria-label': text.name },
          }}
        />
        <Button type="submit" variant="outlined" size="small">
          {text.rename}
        </Button>
      </Stack>
      <form method="post" action={resolveSurfacePath(SECURITY_REMOVE_ACTION)}>
        <HostFields antiforgeryToken={antiforgeryToken} />
        <input type="hidden" name={CREDENTIAL_ID_FIELD} value={factor.credentialId} />
        <Button
          type="submit"
          variant="outlined"
          color="error"
          size="small"
          aria-label={`${text.remove}: ${factor.name}`}
        >
          {text.remove}
        </Button>
      </form>
    </Stack>
  );
}
