import type { Meta, StoryObj } from '@storybook/react-vite';
import { ConnectionFormDialog, emptyConnectionFormValues } from './ConnectionFormDialog.js';

const meta: Meta<typeof ConnectionFormDialog> = {
  title: 'Management/ConnectionFormDialog',
  component: ConnectionFormDialog,
  args: {
    open: true,
    onSubmit: () => undefined,
    onCancel: () => undefined,
  },
};
export default meta;

type Story = StoryObj<typeof ConnectionFormDialog>;

export const Create: Story = {
  args: {
    title: 'Create connection',
    submitLabel: 'Create',
    initialValues: emptyConnectionFormValues,
  },
};

export const Edit: Story = {
  args: {
    title: 'Edit connection',
    submitLabel: 'Save',
    nameEditable: false,
    initialValues: {
      ...emptyConnectionFormValues,
      name: 'staff',
      displayName: 'Staff',
    },
  },
};

export const Oidc: Story = {
  args: {
    title: 'Edit connection',
    submitLabel: 'Save',
    nameEditable: false,
    strategies: ['local', 'oidc'],
    issuerLocked: true,
    initialValues: {
      ...emptyConnectionFormValues,
      name: 'corp',
      displayName: 'Corp',
      strategy: 'oidc',
      issuer: 'https://idp.example.com',
      clientId: 'client-1',
      claimMappings: [{ target: 'email', sources: 'email, mail' }],
    },
  },
};

export const WithError: Story = {
  args: {
    title: 'Create connection',
    submitLabel: 'Create',
    initialValues: emptyConnectionFormValues,
    error: 'A connection with that name already exists.',
  },
};
