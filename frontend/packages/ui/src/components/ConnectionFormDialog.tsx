import { useEffect, useRef, useState } from 'react';
import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import FormControlLabel from '@mui/material/FormControlLabel';
import MenuItem from '@mui/material/MenuItem';
import Stack from '@mui/material/Stack';
import Switch from '@mui/material/Switch';
import TextField from '@mui/material/TextField';

/**
 * The connection form's own field shape. `name` and `strategy` are immutable after create; `store` is the named
 * local-account store, which the container writes into the connection's `options.store`.
 */
export type ConnectionFormValues = {
  readonly name: string;
  readonly displayName: string;
  readonly strategy: string;
  readonly store: string;
  readonly isEnabled: boolean;
  /** An `oidc` connection's issuer. */
  readonly issuer: string;
  /** An `oidc` connection's client id at its provider. */
  readonly clientId: string;
  /** How an `oidc` connection authenticates to its provider's token endpoint. */
  readonly clientAuthenticationMethod: OidcClientAuthenticationMethod;
  /** An `oidc` connection's scopes, separated by spaces. */
  readonly scopes: string;
  /** An `oidc` connection's claim mapping rows; `sources` are upstream claim types separated by commas. */
  readonly claimMappings: readonly { readonly target: string; readonly sources: string }[];
};

/** How an `oidc` connection authenticates to its provider's token endpoint. */
export type OidcClientAuthenticationMethod =
  'client_secret_basic' | 'client_secret_post' | 'private_key_jwt';

const CLIENT_AUTHENTICATION_METHODS: readonly OidcClientAuthenticationMethod[] = [
  'client_secret_basic',
  'client_secret_post',
  'private_key_jwt',
];

const OPTIONS_MEMBERS: readonly string[] = [
  'issuer',
  'client_id',
  'client_authentication_method',
  'scopes',
  'claim_mapping',
];

const isRecord = (value: unknown): value is Readonly<Record<string, unknown>> =>
  typeof value === 'object' && value !== null && !Array.isArray(value);

/** The scopes an oidc connection asks for when its options name none. */
const DEFAULT_SCOPES = 'openid profile email';

/**
 * The options object the management API takes for an `oidc` connection. Every member of `current` that the form does
 * not edit is kept as it is, and `claim_mapping.claims` is written only while a row exists.
 */
export function toOidcOptions(
  values: ConnectionFormValues,
  current?: Readonly<Record<string, unknown>>,
): Record<string, unknown> {
  const options: Record<string, unknown> = {
    ...current,
    issuer: values.issuer.trim(),
    client_id: values.clientId.trim(),
    client_authentication_method: values.clientAuthenticationMethod,
    scopes: values.scopes.split(/\s+/).filter((scope) => scope.length > 0),
  };
  const mapping = isRecord(current?.['claim_mapping']) ? current['claim_mapping'] : {};
  const otherMembers = Object.fromEntries(
    Object.entries(mapping).filter(([member]) => member !== 'claims'),
  );
  const rows = values.claimMappings.filter((row) => row.target.trim().length > 0);
  if (rows.length > 0) {
    options['claim_mapping'] = {
      ...otherMembers,
      claims: Object.fromEntries(
        rows.map((row) => [
          row.target.trim(),
          row.sources
            .split(',')
            .map((source) => source.trim())
            .filter((source) => source.length > 0),
        ]),
      ),
    };
  } else if (Object.keys(otherMembers).length > 0) {
    options['claim_mapping'] = otherMembers;
  } else {
    delete options['claim_mapping'];
  }
  return options;
}

/** The form's `oidc` fields from a connection's options, with the defaults for a member it lacks. */
export function fromOidcOptions(
  options: Readonly<Record<string, unknown>>,
): Pick<
  ConnectionFormValues,
  'issuer' | 'clientId' | 'clientAuthenticationMethod' | 'scopes' | 'claimMappings'
> {
  const method = options['client_authentication_method'];
  const scopes = options['scopes'];
  const mapping = options['claim_mapping'];
  const claims = isRecord(mapping) && isRecord(mapping['claims']) ? mapping['claims'] : {};
  return {
    issuer: typeof options['issuer'] === 'string' ? options['issuer'] : '',
    clientId: typeof options['client_id'] === 'string' ? options['client_id'] : '',
    clientAuthenticationMethod:
      CLIENT_AUTHENTICATION_METHODS.find((m) => m === method) ?? 'client_secret_basic',
    scopes: Array.isArray(scopes) ? scopes.join(' ') : DEFAULT_SCOPES,
    claimMappings: Object.entries(claims).map(([target, sources]) => ({
      target,
      sources: Array.isArray(sources) ? sources.join(', ') : '',
    })),
  };
}

/** A `400`'s options error: the member it names and the message after `": "`, or `undefined` for other text. */
export function parseOptionsFieldError(
  detail: string,
): { readonly member: string; readonly message: string } | undefined {
  const member = OPTIONS_MEMBERS.find((m) => detail.startsWith(`${m}: `));
  return member === undefined ? undefined : { member, message: detail.slice(member.length + 2) };
}

export type ConnectionFormDialogProps = {
  readonly open: boolean;
  readonly title: string;
  readonly submitLabel: string;
  readonly initialValues: ConnectionFormValues;
  /** Whether the name, strategy and store may be edited. False on edit, since all three are immutable. */
  readonly nameEditable?: boolean;
  /** The registered strategies the select offers. */
  readonly strategies?: readonly string[];
  readonly isSubmitting?: boolean;
  readonly error?: string | undefined;
  /** Whether the issuer is read-only because the connection has identities. */
  readonly issuerLocked?: boolean;
  /**
   * Each options member's error text, keyed by `issuer`, `client_id`, `client_authentication_method`, `scopes` or
   * `claim_mapping`.
   */
  readonly fieldErrors?: Readonly<Record<string, string>>;
  readonly onSubmit: (values: ConnectionFormValues) => void;
  readonly onCancel: () => void;
};

export const emptyConnectionFormValues: ConnectionFormValues = {
  name: '',
  displayName: '',
  strategy: 'local',
  store: 'default',
  isEnabled: true,
  issuer: '',
  clientId: '',
  clientAuthenticationMethod: 'client_secret_basic',
  scopes: DEFAULT_SCOPES,
  claimMappings: [],
};

const DEFAULT_STRATEGIES: readonly string[] = ['local'];

const NAME_PATTERN = /^[A-Za-z0-9][A-Za-z0-9_-]{0,127}$/;

/** Whether a name is 1 to 128 ASCII letters, digits, `-` and `_`, starting with a letter or digit. */
export function isValidConnectionName(name: string): boolean {
  return NAME_PATTERN.test(name);
}

/**
 * Stateless connection create/edit form rendered in a dialog. The name, strategy and store are immutable after
 * creation, so they are read-only when {@link ConnectionFormDialogProps.nameEditable} is false. The name is validated
 * like the server's connection name rules. The field state is local because it is intrinsic to the controlled inputs
 * (it reseeds on the rising edge of `open`), so the component still renders in isolation under Storybook/RTL. All
 * persistence and server-error handling lives in the container that wires the mutation.
 */
export function ConnectionFormDialog({
  open,
  title,
  submitLabel,
  initialValues,
  nameEditable = true,
  strategies = DEFAULT_STRATEGIES,
  isSubmitting = false,
  error,
  issuerLocked = false,
  fieldErrors,
  onSubmit,
  onCancel,
}: ConnectionFormDialogProps) {
  const [values, setValues] = useState<ConnectionFormValues>(initialValues);
  const wasOpenRef = useRef(open);

  useEffect(() => {
    if (open && !wasOpenRef.current) {
      setValues(initialValues);
    }
    wasOpenRef.current = open;
  }, [open, initialValues]);

  const name = values.name.trim();
  const displayName = values.displayName.trim();
  const store = values.store.trim();
  const nameInvalid = nameEditable && name.length > 0 && !isValidConnectionName(name);
  const isOidc = values.strategy === 'oidc';
  const issuer = values.issuer.trim();
  const clientId = values.clientId.trim();
  const canSubmit =
    displayName.length > 0 &&
    (isOidc ? issuer.length > 0 && clientId.length > 0 : store.length > 0) &&
    (!nameEditable || isValidConnectionName(name)) &&
    !isSubmitting;

  const handleSubmit = () => {
    onSubmit({
      name,
      displayName,
      strategy: values.strategy,
      store,
      isEnabled: values.isEnabled,
      issuer,
      clientId,
      clientAuthenticationMethod: values.clientAuthenticationMethod,
      scopes: values.scopes.trim(),
      claimMappings: values.claimMappings.map((row) => ({
        target: row.target.trim(),
        sources: row.sources.trim(),
      })),
    });
  };

  const setMapping = (index: number, change: { target?: string; sources?: string }) =>
    setValues((v) => ({
      ...v,
      claimMappings: v.claimMappings.map((row, i) => (i === index ? { ...row, ...change } : row)),
    }));

  return (
    <Dialog open={open} onClose={onCancel} fullWidth maxWidth="sm">
      <DialogTitle>{title}</DialogTitle>
      <DialogContent>
        <Stack spacing={2} sx={{ mt: 1 }}>
          {error && (
            <Alert severity="error" data-testid="connection-form-error">
              {error}
            </Alert>
          )}
          <TextField
            label="Name"
            value={values.name}
            onChange={(event) => setValues((v) => ({ ...v, name: event.target.value }))}
            required={nameEditable}
            disabled={!nameEditable}
            fullWidth
            {...(nameEditable ? { autoFocus: true } : {})}
            error={nameInvalid}
            helperText={
              nameEditable
                ? 'Letters, digits, - and _, up to 128 characters, starting with a letter or digit.'
                : 'The name is immutable after creation.'
            }
            slotProps={{ htmlInput: { 'data-testid': 'connection-name' } }}
          />
          <TextField
            label="Display name"
            value={values.displayName}
            onChange={(event) => setValues((v) => ({ ...v, displayName: event.target.value }))}
            required
            fullWidth
            {...(nameEditable ? {} : { autoFocus: true })}
            slotProps={{ htmlInput: { 'data-testid': 'connection-display-name' } }}
          />
          <TextField
            select
            label="Strategy"
            value={values.strategy}
            onChange={(event) => setValues((v) => ({ ...v, strategy: event.target.value }))}
            disabled={!nameEditable}
            fullWidth
            slotProps={{ htmlInput: { 'data-testid': 'connection-strategy' } }}
          >
            {strategies.map((strategy) => (
              <MenuItem key={strategy} value={strategy}>
                {strategy}
              </MenuItem>
            ))}
          </TextField>
          {isOidc ? (
            <>
              <TextField
                label="Issuer"
                id="connection-issuer"
                value={values.issuer}
                onChange={(event) => setValues((v) => ({ ...v, issuer: event.target.value }))}
                required
                fullWidth
                error={fieldErrors?.['issuer'] !== undefined}
                helperText={
                  fieldErrors?.['issuer'] ??
                  (issuerLocked
                    ? 'The issuer cannot change while the connection has identities.'
                    : undefined)
                }
                slotProps={{ input: { readOnly: issuerLocked } }}
              />
              <TextField
                label="Client ID"
                id="connection-client-id"
                value={values.clientId}
                onChange={(event) => setValues((v) => ({ ...v, clientId: event.target.value }))}
                required
                fullWidth
                error={fieldErrors?.['client_id'] !== undefined}
                helperText={fieldErrors?.['client_id']}
              />
              <TextField
                select
                label="Client authentication method"
                id="connection-client-authentication-method"
                value={values.clientAuthenticationMethod}
                onChange={(event) =>
                  setValues((v) => ({
                    ...v,
                    clientAuthenticationMethod: event.target
                      .value as OidcClientAuthenticationMethod,
                  }))
                }
                fullWidth
                error={fieldErrors?.['client_authentication_method'] !== undefined}
                helperText={fieldErrors?.['client_authentication_method']}
              >
                {CLIENT_AUTHENTICATION_METHODS.map((method) => (
                  <MenuItem key={method} value={method}>
                    {method}
                  </MenuItem>
                ))}
              </TextField>
              <TextField
                label="Scopes"
                id="connection-scopes"
                value={values.scopes}
                onChange={(event) => setValues((v) => ({ ...v, scopes: event.target.value }))}
                fullWidth
                error={fieldErrors?.['scopes'] !== undefined}
                helperText={fieldErrors?.['scopes'] ?? 'Separated by spaces.'}
              />
              {fieldErrors?.['claim_mapping'] !== undefined && (
                <Alert severity="error">{fieldErrors['claim_mapping']}</Alert>
              )}
              {values.claimMappings.map((row, index) => (
                <Stack
                  // eslint-disable-next-line @eslint-react/no-array-index-key -- rows have no identity besides their position
                  key={index}
                  direction="row"
                  spacing={1}
                  data-testid="connection-claim-mapping-row"
                >
                  <TextField
                    label="Claim"
                    value={row.target}
                    onChange={(event) => setMapping(index, { target: event.target.value })}
                    fullWidth
                    slotProps={{ htmlInput: { 'data-testid': 'connection-claim-mapping-target' } }}
                  />
                  <TextField
                    label="Sources"
                    value={row.sources}
                    onChange={(event) => setMapping(index, { sources: event.target.value })}
                    helperText="Upstream claim types, separated by commas."
                    fullWidth
                    slotProps={{ htmlInput: { 'data-testid': 'connection-claim-mapping-sources' } }}
                  />
                  <Button
                    onClick={() =>
                      setValues((v) => ({
                        ...v,
                        claimMappings: v.claimMappings.filter((_, i) => i !== index),
                      }))
                    }
                    data-testid="connection-claim-mapping-remove"
                  >
                    Remove
                  </Button>
                </Stack>
              ))}
              <Button
                id="connection-claim-mapping-add"
                onClick={() =>
                  setValues((v) => ({
                    ...v,
                    claimMappings: [...v.claimMappings, { target: '', sources: '' }],
                  }))
                }
              >
                Add claim mapping
              </Button>
            </>
          ) : (
            <TextField
              label="Store"
              value={values.store}
              onChange={(event) => setValues((v) => ({ ...v, store: event.target.value }))}
              required={nameEditable}
              disabled={!nameEditable}
              fullWidth
              helperText={
                nameEditable
                  ? "The named local-account store that holds this connection's accounts."
                  : "The named local-account store that holds this connection's accounts. It is fixed when the connection is created."
              }
              slotProps={{ htmlInput: { 'data-testid': 'connection-store' } }}
            />
          )}
          <FormControlLabel
            control={
              <Switch
                checked={values.isEnabled}
                onChange={(event) => setValues((v) => ({ ...v, isEnabled: event.target.checked }))}
              />
            }
            label="Enabled"
          />
        </Stack>
      </DialogContent>
      <DialogActions>
        <Button onClick={onCancel} disabled={isSubmitting} data-testid="connection-form-cancel">
          Cancel
        </Button>
        <Button
          variant="contained"
          onClick={handleSubmit}
          disabled={!canSubmit}
          data-testid="connection-form-submit"
        >
          {isSubmitting ? 'Saving…' : submitLabel}
        </Button>
      </DialogActions>
    </Dialog>
  );
}
