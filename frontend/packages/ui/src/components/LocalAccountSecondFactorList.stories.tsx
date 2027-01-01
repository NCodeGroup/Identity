import type { Meta, StoryObj } from '@storybook/react-vite';
import { LocalAccountSecondFactorList } from './LocalAccountSecondFactorList.js';

const meta: Meta<typeof LocalAccountSecondFactorList> = {
  title: 'Management/LocalAccountSecondFactorList',
  component: LocalAccountSecondFactorList,
};
export default meta;

type Story = StoryObj<typeof LocalAccountSecondFactorList>;

export const Empty: Story = {
  args: { factors: [], isRemoving: false, onRemove: () => undefined, onRemoveAll: () => undefined },
};

export const WithFactors: Story = {
  args: {
    factors: [
      {
        credentialId: 'c1',
        kind: 'email',
        name: 'Mailed code',
        createdAt: '2026-01-02T03:04:05Z',
        lastUsedAt: null,
        isSuspended: false,
      },
      {
        credentialId: 'c2',
        kind: 'totp',
        name: 'Phone',
        createdAt: '2026-01-02T03:04:05Z',
        lastUsedAt: '2026-02-03T04:05:06Z',
        isSuspended: true,
      },
    ],
    isRemoving: false,
    onRemove: () => undefined,
    onRemoveAll: () => undefined,
  },
};
