import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, within } from '@testing-library/react';
import {
  ConnectionFormDialog,
  emptyConnectionFormValues,
  fromOidcOptions,
  isValidConnectionName,
  parseOptionsFieldError,
  toOidcOptions,
} from './ConnectionFormDialog.js';

const oidcDefaults = {
  issuer: '',
  clientId: '',
  clientAuthenticationMethod: 'client_secret_basic',
  scopes: 'openid profile email',
  claimMappings: [],
};

const oidcValues = {
  ...emptyConnectionFormValues,
  name: 'corp',
  displayName: 'Corp',
  strategy: 'oidc',
  issuer: 'https://idp.example.com',
  clientId: 'client-1',
};

const renderOidc = (props: Partial<Parameters<typeof ConnectionFormDialog>[0]> = {}) =>
  render(
    <ConnectionFormDialog
      open
      title="Create connection"
      submitLabel="Create"
      strategies={['local', 'oidc']}
      initialValues={oidcValues}
      onSubmit={vi.fn()}
      onCancel={vi.fn()}
      {...props}
    />,
  );

describe('toOidcOptions, fromOidcOptions and parseOptionsFieldError', () => {
  it('round-trips the oidc fields', () => {
    const values = {
      ...oidcValues,
      clientAuthenticationMethod: 'private_key_jwt' as const,
      scopes: 'openid  email',
      claimMappings: [{ target: 'email', sources: 'email, mail' }],
    };
    const options = toOidcOptions(values);
    expect(options).toEqual({
      issuer: 'https://idp.example.com',
      client_id: 'client-1',
      client_authentication_method: 'private_key_jwt',
      scopes: ['openid', 'email'],
      claim_mapping: { claims: { email: ['email', 'mail'] } },
    });
    expect(fromOidcOptions(options)).toEqual({
      issuer: 'https://idp.example.com',
      clientId: 'client-1',
      clientAuthenticationMethod: 'private_key_jwt',
      scopes: 'openid email',
      claimMappings: [{ target: 'email', sources: 'email, mail' }],
    });
  });

  it('uses the defaults for a member the options lack', () => {
    expect(fromOidcOptions({ client_authentication_method: 'other', claim_mapping: 1 })).toEqual({
      issuer: '',
      clientId: '',
      clientAuthenticationMethod: 'client_secret_basic',
      scopes: 'openid profile email',
      claimMappings: [],
    });
    expect(fromOidcOptions({ claim_mapping: { claims: { a: 1 } } }).claimMappings).toEqual([
      { target: 'a', sources: '' },
    ]);
  });

  it('keeps the members of the current options that the form does not edit', () => {
    const options = toOidcOptions(oidcValues, {
      presented_tokens: { enabled: true },
      claim_mapping: { claims: { old: ['x'] }, trust_unmarked_email: true },
    });
    expect(options['presented_tokens']).toEqual({ enabled: true });
    expect(options['claim_mapping']).toEqual({ trust_unmarked_email: true });
  });

  it('drops a claim_mapping whose rows were all removed', () => {
    const options = toOidcOptions(oidcValues, { claim_mapping: { claims: { old: ['x'] } } });
    expect(options).not.toHaveProperty('claim_mapping');
  });

  it('keeps the other members of the claim mapping beside its rows', () => {
    const options = toOidcOptions(
      { ...oidcValues, claimMappings: [{ target: 'name', sources: 'name' }] },
      { claim_mapping: { claims: { old: ['x'] }, trust_unmarked_email: true } },
    );
    expect(options['claim_mapping']).toEqual({
      trust_unmarked_email: true,
      claims: { name: ['name'] },
    });
  });

  it('reads the member of an options error and ignores other text', () => {
    expect(parseOptionsFieldError('issuer: must be an https URL.')).toEqual({
      member: 'issuer',
      message: 'must be an https URL.',
    });
    expect(parseOptionsFieldError('Something else went wrong.')).toBeUndefined();
  });
});

describe('ConnectionFormDialog oidc fields', () => {
  it('renders the oidc fields for oidc and not for local', () => {
    const { unmount } = renderOidc();
    expect(document.getElementById('connection-issuer')).not.toBeNull();
    expect(document.getElementById('connection-client-id')).not.toBeNull();
    expect(document.getElementById('connection-client-authentication-method')).not.toBeNull();
    expect(document.getElementById('connection-scopes')).not.toBeNull();
    expect(document.getElementById('connection-claim-mapping-add')).not.toBeNull();
    expect(screen.queryByTestId('connection-store')).toBeNull();
    unmount();
    renderOidc({ initialValues: emptyConnectionFormValues });
    expect(document.getElementById('connection-issuer')).toBeNull();
    expect(screen.getByTestId('connection-store')).toBeInTheDocument();
  });

  it('adds, edits and removes a mapping row and submits the fields', () => {
    const onSubmit = vi.fn();
    renderOidc({ onSubmit });
    fireEvent.click(document.getElementById('connection-claim-mapping-add')!);
    fireEvent.change(screen.getByTestId('connection-claim-mapping-target'), {
      target: { value: ' email ' },
    });
    fireEvent.change(screen.getByTestId('connection-claim-mapping-sources'), {
      target: { value: ' mail ' },
    });
    fireEvent.change(document.getElementById('connection-issuer')!, {
      target: { value: 'https://other.example.com' },
    });
    fireEvent.change(document.getElementById('connection-client-id')!, {
      target: { value: 'client-2' },
    });
    fireEvent.change(document.getElementById('connection-scopes')!, {
      target: { value: 'openid' },
    });
    fireEvent.mouseDown(screen.getByRole('combobox', { name: 'Client authentication method' }));
    fireEvent.click(
      within(screen.getByRole('listbox')).getByRole('option', { name: 'client_secret_post' }),
    );
    fireEvent.click(screen.getByTestId('connection-form-submit'));
    expect(onSubmit).toHaveBeenCalledExactlyOnceWith({
      ...oidcValues,
      issuer: 'https://other.example.com',
      clientId: 'client-2',
      clientAuthenticationMethod: 'client_secret_post',
      scopes: 'openid',
      claimMappings: [{ target: 'email', sources: 'mail' }],
    });
    fireEvent.click(screen.getByTestId('connection-claim-mapping-remove'));
    expect(screen.queryByTestId('connection-claim-mapping-row')).toBeNull();
  });

  it('makes the issuer read-only when it is locked', () => {
    renderOidc({ issuerLocked: true });
    expect(document.getElementById('connection-issuer')).toHaveAttribute('readonly');
    expect(
      screen.getByText('The issuer cannot change while the connection has identities.'),
    ).toBeInTheDocument();
  });

  it('shows a field error on its field', () => {
    renderOidc({
      fieldErrors: {
        issuer: 'issuer is bad',
        client_id: 'client is bad',
        client_authentication_method: 'method is bad',
        scopes: 'scopes are bad',
        claim_mapping: 'mapping is bad',
      },
    });
    for (const text of [
      'issuer is bad',
      'client is bad',
      'method is bad',
      'scopes are bad',
      'mapping is bad',
    ]) {
      expect(screen.getByText(text)).toBeInTheDocument();
    }
  });

  it('refuses to submit without an issuer or a client id', () => {
    renderOidc({ initialValues: { ...oidcValues, issuer: '' } });
    expect(screen.getByTestId('connection-form-submit')).toBeDisabled();
    fireEvent.change(document.getElementById('connection-issuer')!, {
      target: { value: 'https://idp.example.com' },
    });
    expect(screen.getByTestId('connection-form-submit')).toBeEnabled();
    fireEvent.change(document.getElementById('connection-client-id')!, { target: { value: ' ' } });
    expect(screen.getByTestId('connection-form-submit')).toBeDisabled();
  });
});

describe('isValidConnectionName', () => {
  it('accepts letters, digits, - and _ after a letter or digit, up to 128 characters', () => {
    expect(isValidConnectionName('staff-1_a')).toBe(true);
    expect(isValidConnectionName('a'.repeat(128))).toBe(true);
    expect(isValidConnectionName('a'.repeat(129))).toBe(false);
    expect(isValidConnectionName('_staff')).toBe(false);
    expect(isValidConnectionName('-staff')).toBe(false);
    expect(isValidConnectionName('sta ff')).toBe(false);
    expect(isValidConnectionName('')).toBe(false);
  });
});

describe('ConnectionFormDialog', () => {
  it('submits the trimmed name, display name, strategy, store and enabled toggle', () => {
    const onSubmit = vi.fn();
    render(
      <ConnectionFormDialog
        open
        title="Create connection"
        submitLabel="Create"
        initialValues={emptyConnectionFormValues}
        onSubmit={onSubmit}
        onCancel={vi.fn()}
      />,
    );
    fireEvent.change(screen.getByTestId('connection-name'), { target: { value: '  staff  ' } });
    fireEvent.change(screen.getByTestId('connection-display-name'), {
      target: { value: '  Staff  ' },
    });
    fireEvent.change(screen.getByTestId('connection-store'), { target: { value: ' staff-db ' } });
    fireEvent.click(screen.getByRole('switch', { name: 'Enabled' }));
    fireEvent.click(screen.getByTestId('connection-form-submit'));
    expect(onSubmit).toHaveBeenCalledExactlyOnceWith({
      name: 'staff',
      displayName: 'Staff',
      strategy: 'local',
      store: 'staff-db',
      isEnabled: false,
      ...oidcDefaults,
    });
  });

  it('blocks submit until the name is valid and the display name is provided', () => {
    render(
      <ConnectionFormDialog
        open
        title="Create connection"
        submitLabel="Create"
        initialValues={emptyConnectionFormValues}
        onSubmit={vi.fn()}
        onCancel={vi.fn()}
      />,
    );
    expect(screen.getByTestId('connection-form-submit')).toBeDisabled();
    expect(screen.getByTestId('connection-store')).toBeEnabled();
    fireEvent.change(screen.getByTestId('connection-name'), { target: { value: 'bad name' } });
    fireEvent.change(screen.getByTestId('connection-display-name'), { target: { value: 'Staff' } });
    expect(screen.getByTestId('connection-form-submit')).toBeDisabled();
    fireEvent.change(screen.getByTestId('connection-name'), { target: { value: 'staff' } });
    expect(screen.getByTestId('connection-form-submit')).toBeEnabled();
    fireEvent.change(screen.getByTestId('connection-store'), { target: { value: '  ' } });
    expect(screen.getByTestId('connection-form-submit')).toBeDisabled();
  });

  it('submits the strategy picked from the strategy select', () => {
    const onSubmit = vi.fn();
    render(
      <ConnectionFormDialog
        open
        title="Create connection"
        submitLabel="Create"
        strategies={['local', 'corp']}
        initialValues={{ ...emptyConnectionFormValues, name: 'staff', displayName: 'Staff' }}
        onSubmit={onSubmit}
        onCancel={vi.fn()}
      />,
    );
    fireEvent.mouseDown(screen.getByRole('combobox', { name: 'Strategy' }));
    fireEvent.click(within(screen.getByRole('listbox')).getByRole('option', { name: 'corp' }));
    fireEvent.click(screen.getByTestId('connection-form-submit'));
    expect(onSubmit).toHaveBeenCalledExactlyOnceWith({
      name: 'staff',
      displayName: 'Staff',
      strategy: 'corp',
      store: 'default',
      isEnabled: true,
      ...oidcDefaults,
    });
  });

  it('locks the name and strategy when they are not editable', () => {
    const onSubmit = vi.fn();
    render(
      <ConnectionFormDialog
        open
        title="Edit connection"
        submitLabel="Save"
        nameEditable={false}
        initialValues={{
          ...emptyConnectionFormValues,
          name: 'staff',
          displayName: 'Staff',
        }}
        onSubmit={onSubmit}
        onCancel={vi.fn()}
      />,
    );
    expect(screen.getByTestId('connection-name')).toBeDisabled();
    expect(screen.getByTestId('connection-store')).toBeDisabled();
    expect(screen.getByText('The name is immutable after creation.')).toBeInTheDocument();
    fireEvent.change(screen.getByTestId('connection-display-name'), {
      target: { value: ' Staff members ' },
    });
    fireEvent.click(screen.getByTestId('connection-form-submit'));
    expect(onSubmit).toHaveBeenCalledExactlyOnceWith({
      name: 'staff',
      displayName: 'Staff members',
      strategy: 'local',
      store: 'default',
      isEnabled: true,
      ...oidcDefaults,
    });
  });

  it('surfaces a server error and blocks actions while submitting', () => {
    render(
      <ConnectionFormDialog
        open
        title="Create connection"
        submitLabel="Create"
        initialValues={emptyConnectionFormValues}
        isSubmitting
        error="Boom"
        onSubmit={vi.fn()}
        onCancel={vi.fn()}
      />,
    );
    expect(screen.getByTestId('connection-form-error')).toHaveTextContent('Boom');
    expect(screen.getByTestId('connection-form-submit')).toBeDisabled();
    expect(screen.getByTestId('connection-form-submit')).toHaveTextContent('Saving…');
    expect(screen.getByTestId('connection-form-cancel')).toBeDisabled();
  });

  it('invokes onCancel from the cancel button', () => {
    const onCancel = vi.fn();
    const onSubmit = vi.fn();
    render(
      <ConnectionFormDialog
        open
        title="Create connection"
        submitLabel="Create"
        initialValues={emptyConnectionFormValues}
        onSubmit={onSubmit}
        onCancel={onCancel}
      />,
    );
    fireEvent.click(screen.getByTestId('connection-form-cancel'));
    expect(onCancel).toHaveBeenCalledOnce();
    expect(onSubmit).not.toHaveBeenCalled();
  });

  it('reseeds from initialValues on reopen', () => {
    const props = {
      title: 'Edit connection',
      submitLabel: 'Save',
      nameEditable: false,
      onSubmit: vi.fn(),
      onCancel: vi.fn(),
    };
    const first = {
      ...emptyConnectionFormValues,
      name: 'a',
      displayName: 'A',
    };
    const { rerender } = render(<ConnectionFormDialog {...props} open initialValues={first} />);
    fireEvent.change(screen.getByTestId('connection-display-name'), {
      target: { value: 'Unsaved' },
    });
    rerender(<ConnectionFormDialog {...props} open initialValues={first} />);
    expect(screen.getByTestId('connection-display-name')).toHaveValue('Unsaved');
    rerender(<ConnectionFormDialog {...props} open={false} initialValues={first} />);
    rerender(
      <ConnectionFormDialog
        {...props}
        open
        initialValues={{ ...first, name: 'b', displayName: 'B', isEnabled: false }}
      />,
    );
    expect(screen.getByTestId('connection-name')).toHaveValue('b');
    expect(screen.getByTestId('connection-display-name')).toHaveValue('B');
    expect(screen.getByRole('switch', { name: 'Enabled' })).not.toBeChecked();
  });
});
