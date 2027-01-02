import type { Meta, StoryObj } from '@storybook/react-vite';
import type { SecretResource } from '@ncodegroup/identity-api';
import { ConnectionCredentialsPanel } from './ConnectionCredentialsPanel.js';

const meta: Meta<typeof ConnectionCredentialsPanel> = {
  title: 'Management/ConnectionCredentialsPanel',
  component: ConnectionCredentialsPanel,
};
export default meta;

type Story = StoryObj<typeof ConnectionCredentialsPanel>;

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

const callbacks = {
  onStoreSharedSecret: () => undefined,
  onGenerateKeyPair: () => undefined,
  onRotate: () => undefined,
  onDelete: () => undefined,
  onExportPublicKey: () =>
    Promise.resolve({ secretId: 's2', secretType: 'rsa', jwk: { kty: 'RSA' }, pem: '' }),
  isSubmitting: false,
};

export const Populated: Story = {
  args: { ...callbacks, credentials: [shared, keyPair] },
};

export const Empty: Story = {
  args: { ...callbacks, credentials: [] },
};
