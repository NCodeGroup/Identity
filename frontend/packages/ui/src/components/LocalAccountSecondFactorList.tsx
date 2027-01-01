import { useState } from 'react';
import type { LocalAccountSecondFactor } from '@ncodegroup/identity-api';
import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import Stack from '@mui/material/Stack';
import Table from '@mui/material/Table';
import TableBody from '@mui/material/TableBody';
import TableCell from '@mui/material/TableCell';
import TableHead from '@mui/material/TableHead';
import TableRow from '@mui/material/TableRow';
import Typography from '@mui/material/Typography';
import { ConfirmDialog } from './ConfirmDialog.js';

export type LocalAccountSecondFactorListProps = {
  /** The account's enrolled second factors. */
  readonly factors: readonly LocalAccountSecondFactor[];
  readonly isRemoving: boolean;
  /** A server-side error surfaced after a failed removal. */
  readonly error?: string | undefined;
  readonly onRemove: (credentialId: string) => void;
  readonly onRemoveAll: () => void;
};

/** What a confirmed action does: remove one factor, or every factor of the account. */
type PendingAction =
  { readonly kind: 'one'; readonly credentialId: string } | { readonly kind: 'all' };

/** Formats an ISO-8601 instant for display, falling back to the raw value if it is unparseable. */
function formatInstant(value: string): string {
  const parsed = Date.parse(value);
  return Number.isNaN(parsed) ? value : new Date(parsed).toLocaleString();
}

/**
 * Presentational list of an account's second factors. It keeps only the open state of its confirmation dialog; the
 * callbacks run once the administrator confirms, and persistence lives in the container.
 */
export function LocalAccountSecondFactorList({
  factors,
  isRemoving,
  error,
  onRemove,
  onRemoveAll,
}: LocalAccountSecondFactorListProps) {
  const [pending, setPending] = useState<PendingAction | null>(null);

  const handleConfirm = () => {
    if (pending?.kind === 'one') {
      onRemove(pending.credentialId);
    } else if (pending?.kind === 'all') {
      onRemoveAll();
    }
    setPending(null);
  };

  return (
    <Stack spacing={2}>
      {error && (
        <Alert severity="error" data-testid="second-factors-error">
          {error}
        </Alert>
      )}
      {factors.length === 0 ? (
        <Typography color="text.secondary" data-testid="second-factors-empty">
          No second factors.
        </Typography>
      ) : (
        <>
          <Table size="small" aria-label="Second factors">
            <TableHead>
              <TableRow>
                <TableCell>Kind</TableCell>
                <TableCell>Name</TableCell>
                <TableCell>Created</TableCell>
                <TableCell>Last used</TableCell>
                <TableCell align="right">Actions</TableCell>
              </TableRow>
            </TableHead>
            <TableBody>
              {factors.map((factor) => (
                <TableRow
                  key={factor.credentialId}
                  data-testid={`second-factor-row-${factor.credentialId}`}
                >
                  <TableCell>
                    {factor.kind}
                    {factor.isSuspended ? ' (Suspended)' : ''}
                  </TableCell>
                  <TableCell>{factor.name}</TableCell>
                  <TableCell>{formatInstant(factor.createdAt)}</TableCell>
                  <TableCell>
                    {factor.lastUsedAt ? formatInstant(factor.lastUsedAt) : 'Never'}
                  </TableCell>
                  <TableCell align="right">
                    <Button
                      color="error"
                      size="small"
                      disabled={isRemoving}
                      onClick={() => setPending({ kind: 'one', credentialId: factor.credentialId })}
                      data-testid={`second-factor-remove-${factor.credentialId}`}
                    >
                      Remove
                    </Button>
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
          <Stack direction="row" sx={{ justifyContent: 'flex-end' }}>
            <Button
              color="error"
              variant="outlined"
              disabled={isRemoving}
              onClick={() => setPending({ kind: 'all' })}
              data-testid="second-factor-remove-all"
            >
              Reset all
            </Button>
          </Stack>
        </>
      )}
      <ConfirmDialog
        open={pending !== null}
        title={pending?.kind === 'all' ? 'Reset all second factors' : 'Remove second factor'}
        message="Removing a second factor ends every session of the account and revokes its grants."
        confirmLabel={pending?.kind === 'all' ? 'Reset all' : 'Remove'}
        isBusy={isRemoving}
        onConfirm={handleConfirm}
        onCancel={() => setPending(null)}
      />
    </Stack>
  );
}
