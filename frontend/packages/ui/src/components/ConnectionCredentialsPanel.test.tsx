import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import type { PublicKeyResource, SecretResource } from '@ncodegroup/identity-api';
import {
  ConnectionCredentialsPanel,
  type ConnectionCredentialsPanelProps,
} from './ConnectionCredentialsPanel.js';

const shared: SecretResource = {
  secretId: 's1',
  keyId: 's1',
  concurrencyToken: 't1',
  use: null,
  algorithm: null,
  createdWhen: '2026-01-02T03:04:05Z',
  activatesWhen: '2026-01-02T03:04:05Z',
  retiresWhen: '2099-01-01T00:00:00Z',
  expiresWhen: '2099-01-01T00:00:00Z',
  secretType: 'symmetric',
  keySizeBits: 256,
  managedBy: null,
  isVerifier: false,
  remoteKeyProvider: null,
};

const keyPair: SecretResource = {
  ...shared,
  secretId: 's2',
  keyId: 's2',
  use: 'sig',
  algorithm: 'PS256',
  secretType: 'rsa',
  keySizeBits: 2048,
};

const publicKey: PublicKeyResource = {
  secretId: 's2',
  secretType: 'rsa',
  jwk: { kty: 'RSA', n: 'bW9k', e: 'AQAB' },
  pem: '-----BEGIN PUBLIC KEY-----\nMIIB\n-----END PUBLIC KEY-----',
};

function renderPanel(overrides: Partial<ConnectionCredentialsPanelProps> = {}) {
  const props: ConnectionCredentialsPanelProps = {
    credentials: [shared, keyPair],
    onStoreSharedSecret: vi.fn(),
    onGenerateKeyPair: vi.fn(),
    onRotate: vi.fn(),
    onDelete: vi.fn(),
    onExportPublicKey: vi.fn().mockResolvedValue(publicKey),
    isSubmitting: false,
    ...overrides,
  };
  render(<ConnectionCredentialsPanel {...props} />);
  return props;
}

function setField(id: string, value: string) {
  fireEvent.change(document.getElementById(id) as HTMLInputElement, { target: { value } });
}

describe('ConnectionCredentialsPanel', () => {
  it('lists each credential without a value and names its kind', () => {
    renderPanel();
    expect(screen.getByTestId('connection-credentials')).toBeInTheDocument();
    expect(screen.getByTestId('connection-credential-row-s1')).toHaveTextContent('Shared secret');
    expect(screen.getByTestId('connection-credential-row-s2')).toHaveTextContent('Key pair');
    expect(screen.getByTestId('connection-credential-row-s2')).toHaveTextContent('PS256');
    expect(screen.queryByTestId('connection-credential-public-key-s1')).not.toBeInTheDocument();
  });

  it('shows an empty message with no credentials', () => {
    renderPanel({ credentials: [] });
    expect(screen.getByTestId('connection-credentials-empty')).toBeInTheDocument();
  });

  it('renders the error and the submitting state', () => {
    renderPanel({ error: 'Refused.', isSubmitting: true });
    expect(screen.getByTestId('connection-credentials-error')).toHaveTextContent('Refused.');
    expect(screen.getByTestId('connection-credentials-submitting')).toBeInTheDocument();
  });

  it('stores a secret from a password field and clears it', () => {
    const props = renderPanel();
    const field = document.getElementById('connection-shared-secret') as HTMLInputElement;
    expect(field.type).toBe('password');
    const store = document.getElementById('connection-store-secret') as HTMLButtonElement;
    expect(store).toBeDisabled();
    setField('connection-shared-secret', 'hunter2');
    setField('connection-credential-expires', '2030-01-02T03:04');
    fireEvent.click(store);
    expect(props.onStoreSharedSecret).toHaveBeenCalledWith(
      'hunter2',
      new Date('2030-01-02T03:04').toISOString(),
    );
    expect(field.value).toBe('');
  });

  it('generates a key pair with the expiry', () => {
    const props = renderPanel();
    const generate = document.getElementById('connection-generate-key-pair') as HTMLButtonElement;
    expect(generate).toBeDisabled();
    setField('connection-credential-expires', '2030-01-02T03:04');
    fireEvent.click(generate);
    expect(props.onGenerateKeyPair).toHaveBeenCalledWith(
      new Date('2030-01-02T03:04').toISOString(),
    );
  });

  it('rotates a shared secret with its value and no activation', () => {
    const props = renderPanel();
    fireEvent.click(screen.getByTestId('connection-credential-rotate-s1'));
    expect(document.getElementById('connection-rotate-activates')).toBeNull();
    expect(screen.getByTestId('connection-rotate-accept')).toBeDisabled();
    setField('connection-rotate-secret', 'next');
    setField('connection-rotate-expires', '2031-01-02T03:04');
    fireEvent.click(screen.getByTestId('connection-rotate-accept'));
    expect(props.onRotate).toHaveBeenCalledWith('s1', {
      value: 'next',
      expiresWhen: new Date('2031-01-02T03:04').toISOString(),
    });
  });

  it('rotates a key pair with its activation and no value', () => {
    const props = renderPanel();
    fireEvent.click(screen.getByTestId('connection-credential-rotate-s2'));
    expect(document.getElementById('connection-rotate-secret')).toBeNull();
    setField('connection-rotate-activates', '2030-06-01T00:00');
    setField('connection-rotate-expires', '2031-01-02T03:04');
    fireEvent.click(screen.getByTestId('connection-rotate-accept'));
    expect(props.onRotate).toHaveBeenCalledWith('s2', {
      expiresWhen: new Date('2031-01-02T03:04').toISOString(),
      activatesWhen: new Date('2030-06-01T00:00').toISOString(),
    });
  });

  it('does not rotate when the dialog is cancelled', () => {
    const props = renderPanel();
    fireEvent.click(screen.getByTestId('connection-credential-rotate-s1'));
    fireEvent.click(screen.getByTestId('connection-rotate-cancel'));
    expect(props.onRotate).not.toHaveBeenCalled();
  });

  it('closes the rotation dialog on escape', async () => {
    const props = renderPanel();
    fireEvent.click(screen.getByTestId('connection-credential-rotate-s1'));
    fireEvent.keyDown(screen.getByRole('dialog'), { key: 'Escape' });
    await waitFor(() => expect(screen.queryByTestId('connection-rotate-accept')).toBeNull());
    expect(props.onRotate).not.toHaveBeenCalled();
  });

  it('closes the public key dialog on escape', async () => {
    renderPanel();
    fireEvent.click(screen.getByTestId('connection-credential-public-key-s2'));
    await screen.findByTestId('export-public-key-id');
    fireEvent.keyDown(screen.getByRole('dialog'), { key: 'Escape' });
    await waitFor(() => expect(screen.queryByTestId('export-public-key-id')).toBeNull());
  });

  it('deletes only after confirmation', () => {
    const props = renderPanel();
    fireEvent.click(screen.getByTestId('connection-credential-delete-s1'));
    expect(props.onDelete).not.toHaveBeenCalled();
    fireEvent.click(screen.getByTestId('confirm-accept'));
    expect(props.onDelete).toHaveBeenCalledWith('s1');
  });

  it('does not delete when the confirmation is cancelled', () => {
    const props = renderPanel();
    fireEvent.click(screen.getByTestId('connection-credential-delete-s1'));
    fireEvent.click(screen.getByTestId('confirm-cancel'));
    expect(props.onDelete).not.toHaveBeenCalled();
  });

  it('shows the public key the callback answers', async () => {
    const props = renderPanel();
    fireEvent.click(screen.getByTestId('connection-credential-public-key-s2'));
    expect(props.onExportPublicKey).toHaveBeenCalledWith('s2');
    expect(await screen.findByTestId('export-public-key-id')).toHaveTextContent('s2');
    await waitFor(() => expect(screen.getByText(/BEGIN PUBLIC KEY/)).toBeInTheDocument());
  });

  it('shows an error when the public key cannot be read', async () => {
    renderPanel({ onExportPublicKey: vi.fn().mockRejectedValue(new Error('No key.')) });
    fireEvent.click(screen.getByTestId('connection-credential-public-key-s2'));
    expect(await screen.findByTestId('export-public-key-error')).toHaveTextContent('No key.');
  });

  it('shows a generic error when the rejection is not an Error', async () => {
    renderPanel({ onExportPublicKey: vi.fn().mockRejectedValue('nope') });
    fireEvent.click(screen.getByTestId('connection-credential-public-key-s2'));
    expect(await screen.findByTestId('export-public-key-error')).toHaveTextContent(
      'The public key could not be read.',
    );
  });
});
