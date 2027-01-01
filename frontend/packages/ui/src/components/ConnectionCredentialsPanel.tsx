import { useState } from 'react';
import type {
  PublicKeyResource,
  RotateConnectionSecretRequest,
  SecretResource,
} from '@ncodegroup/identity-api';
import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import Dialog from '@mui/material/Dialog';
import DialogActions from '@mui/material/DialogActions';
import DialogContent from '@mui/material/DialogContent';
import DialogTitle from '@mui/material/DialogTitle';
import Stack from '@mui/material/Stack';
import Table from '@mui/material/Table';
import TableBody from '@mui/material/TableBody';
import TableCell from '@mui/material/TableCell';
import TableHead from '@mui/material/TableHead';
import TableRow from '@mui/material/TableRow';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { ConfirmDialog } from './ConfirmDialog.js';
import { ExportPublicKeyDialog } from './ExportPublicKeyDialog.js';
import { getSecretLifecycleState } from './SecretTable.js';

export type ConnectionCredentialsPanelProps = {
  /** The connection's credentials: metadata only, never a value. */
  readonly credentials: readonly SecretResource[];
  /** Stores a shared secret the provider issued, with its ISO-8601 expiry. */
  readonly onStoreSharedSecret: (value: string, expiresWhen: string) => void;
  /** Generates a key pair the server holds, with its ISO-8601 expiry. */
  readonly onGenerateKeyPair: (expiresWhen: string) => void;
  /** Rotates a credential: a shared secret's request carries `value`, a key pair's carries `activatesWhen`. */
  readonly onRotate: (secretId: string, request: RotateConnectionSecretRequest) => void;
  readonly onDelete: (secretId: string) => void;
  /** Reads a key pair's public key. */
  readonly onExportPublicKey: (secretId: string) => Promise<PublicKeyResource>;
  readonly isSubmitting: boolean;
  /** A server-side error surfaced after a failed call. */
  readonly error?: string | undefined;
};

/** The symmetric secret type, a shared secret; every other credential is a key pair. */
const sharedSecretType = 'symmetric';

/** Formats an ISO-8601 instant for display, falling back to the raw value if it is unparseable. */
function formatInstant(value: string): string {
  const parsed = Date.parse(value);
  return Number.isNaN(parsed) ? value : new Date(parsed).toLocaleString();
}

/**
 * Converts the value of a `datetime-local` field to an ISO-8601 instant, or `undefined` while it is empty or invalid.
 */
function toInstant(value: string): string | undefined {
  const parsed = Date.parse(value);
  return Number.isNaN(parsed) ? undefined : new Date(parsed).toISOString();
}

/**
 * Presentational panel over a connection's credentials. It lists their metadata, never a value, and keeps only the text
 * of its write-only fields and the open state of its dialogs; persistence lives in the container.
 */
export function ConnectionCredentialsPanel({
  credentials,
  onStoreSharedSecret,
  onGenerateKeyPair,
  onRotate,
  onDelete,
  onExportPublicKey,
  isSubmitting,
  error,
}: ConnectionCredentialsPanelProps) {
  const [expires, setExpires] = useState('');
  const [secretValue, setSecretValue] = useState('');
  const [deleting, setDeleting] = useState<string | null>(null);
  const [rotating, setRotating] = useState<SecretResource | null>(null);
  const [rotateExpires, setRotateExpires] = useState('');
  const [rotateSecret, setRotateSecret] = useState('');
  const [rotateActivates, setRotateActivates] = useState('');
  const [exporting, setExporting] = useState<string | null>(null);
  const [publicKey, setPublicKey] = useState<PublicKeyResource | undefined>(undefined);
  const [exportError, setExportError] = useState<string | undefined>(undefined);

  const expiresWhen = toInstant(expires);
  const [now] = useState(() => Date.now());

  const handleStore = () => {
    if (expiresWhen === undefined || secretValue === '') {
      return;
    }
    onStoreSharedSecret(secretValue, expiresWhen);
    setSecretValue('');
  };

  const handleGenerate = () => {
    if (expiresWhen === undefined) {
      return;
    }
    onGenerateKeyPair(expiresWhen);
  };

  const openRotate = (credential: SecretResource) => {
    setRotateExpires('');
    setRotateSecret('');
    setRotateActivates('');
    setRotating(credential);
  };

  const isSharedRotation = rotating?.secretType === sharedSecretType;
  const rotateExpiresWhen = toInstant(rotateExpires);
  const rotateActivatesWhen = toInstant(rotateActivates);
  const canRotate =
    rotateExpiresWhen !== undefined &&
    (isSharedRotation ? rotateSecret !== '' : rotateActivatesWhen !== undefined);

  const handleRotate = () => {
    if (rotating === null || rotateExpiresWhen === undefined) {
      return;
    }
    if (isSharedRotation) {
      onRotate(rotating.secretId, { value: rotateSecret, expiresWhen: rotateExpiresWhen });
    } else if (rotateActivatesWhen !== undefined) {
      onRotate(rotating.secretId, {
        expiresWhen: rotateExpiresWhen,
        activatesWhen: rotateActivatesWhen,
      });
    }
    setRotateSecret('');
    setRotating(null);
  };

  const handleDelete = () => {
    if (deleting !== null) {
      onDelete(deleting);
    }
    setDeleting(null);
  };

  const handleExport = (secretId: string) => {
    setExporting(secretId);
    setPublicKey(undefined);
    setExportError(undefined);
    onExportPublicKey(secretId).then(setPublicKey, (reason: unknown) =>
      setExportError(
        reason instanceof Error ? reason.message : 'The public key could not be read.',
      ),
    );
  };

  return (
    <Stack spacing={2} data-testid="connection-credentials">
      {error && (
        <Alert severity="error" data-testid="connection-credentials-error">
          {error}
        </Alert>
      )}
      {isSubmitting && (
        <Typography color="text.secondary" data-testid="connection-credentials-submitting">
          Saving…
        </Typography>
      )}
      {credentials.length === 0 ? (
        <Typography color="text.secondary" data-testid="connection-credentials-empty">
          No credentials.
        </Typography>
      ) : (
        <Table size="small" aria-label="Credentials">
          <TableHead>
            <TableRow>
              <TableCell>Kind</TableCell>
              <TableCell>Algorithm</TableCell>
              <TableCell>Created</TableCell>
              <TableCell>Activates</TableCell>
              <TableCell>Expires</TableCell>
              <TableCell>Status</TableCell>
              <TableCell align="right">Actions</TableCell>
            </TableRow>
          </TableHead>
          <TableBody>
            {credentials.map((credential) => (
              <TableRow
                key={credential.secretId}
                data-testid={`connection-credential-row-${credential.secretId}`}
              >
                <TableCell>
                  {credential.secretType === sharedSecretType ? 'Shared secret' : 'Key pair'}
                </TableCell>
                <TableCell>{credential.algorithm ?? ''}</TableCell>
                <TableCell>{formatInstant(credential.createdWhen)}</TableCell>
                <TableCell>{formatInstant(credential.activatesWhen)}</TableCell>
                <TableCell>{formatInstant(credential.expiresWhen)}</TableCell>
                <TableCell>{getSecretLifecycleState(credential, now)}</TableCell>
                <TableCell align="right">
                  {credential.secretType !== sharedSecretType && (
                    <Button
                      size="small"
                      onClick={() => handleExport(credential.secretId)}
                      data-testid={`connection-credential-public-key-${credential.secretId}`}
                    >
                      Public key
                    </Button>
                  )}
                  <Button
                    size="small"
                    disabled={isSubmitting}
                    onClick={() => openRotate(credential)}
                    data-testid={`connection-credential-rotate-${credential.secretId}`}
                  >
                    Rotate
                  </Button>
                  <Button
                    color="error"
                    size="small"
                    disabled={isSubmitting}
                    onClick={() => setDeleting(credential.secretId)}
                    data-testid={`connection-credential-delete-${credential.secretId}`}
                  >
                    Delete
                  </Button>
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      )}
      <Stack spacing={2}>
        <TextField
          id="connection-credential-expires"
          label="Expires"
          type="datetime-local"
          size="small"
          value={expires}
          onChange={(event) => setExpires(event.target.value)}
          slotProps={{ inputLabel: { shrink: true } }}
        />
        <Stack direction="row" spacing={1}>
          <TextField
            id="connection-shared-secret"
            label="Shared secret"
            type="password"
            size="small"
            autoComplete="new-password"
            value={secretValue}
            onChange={(event) => setSecretValue(event.target.value)}
          />
          <Button
            id="connection-store-secret"
            variant="contained"
            disabled={isSubmitting || secretValue === '' || expiresWhen === undefined}
            onClick={handleStore}
          >
            Store secret
          </Button>
          <Button
            id="connection-generate-key-pair"
            variant="outlined"
            disabled={isSubmitting || expiresWhen === undefined}
            onClick={handleGenerate}
          >
            Generate key pair
          </Button>
        </Stack>
      </Stack>
      <Dialog open={rotating !== null} onClose={() => setRotating(null)} maxWidth="xs" fullWidth>
        <DialogTitle>Rotate credential</DialogTitle>
        <DialogContent>
          <Stack spacing={2} sx={{ mt: 1 }}>
            {isSharedRotation ? (
              <TextField
                id="connection-rotate-secret"
                label="Replacement secret"
                type="password"
                size="small"
                autoComplete="new-password"
                value={rotateSecret}
                onChange={(event) => setRotateSecret(event.target.value)}
              />
            ) : (
              <TextField
                id="connection-rotate-activates"
                label="Starts to sign"
                type="datetime-local"
                size="small"
                value={rotateActivates}
                onChange={(event) => setRotateActivates(event.target.value)}
                slotProps={{ inputLabel: { shrink: true } }}
              />
            )}
            <TextField
              id="connection-rotate-expires"
              label="Replacement expires"
              type="datetime-local"
              size="small"
              value={rotateExpires}
              onChange={(event) => setRotateExpires(event.target.value)}
              slotProps={{ inputLabel: { shrink: true } }}
            />
          </Stack>
        </DialogContent>
        <DialogActions>
          <Button onClick={() => setRotating(null)} data-testid="connection-rotate-cancel">
            Cancel
          </Button>
          <Button
            variant="contained"
            disabled={!canRotate}
            onClick={handleRotate}
            data-testid="connection-rotate-accept"
          >
            Rotate
          </Button>
        </DialogActions>
      </Dialog>
      <ConfirmDialog
        open={deleting !== null}
        title="Delete credential"
        message="Deleting a credential stops the connection from using it."
        onConfirm={handleDelete}
        onCancel={() => setDeleting(null)}
      />
      <ExportPublicKeyDialog
        open={exporting !== null}
        secretId={exporting ?? ''}
        publicKey={publicKey}
        isLoading={exporting !== null && publicKey === undefined && exportError === undefined}
        error={exportError}
        onClose={() => setExporting(null)}
      />
    </Stack>
  );
}
