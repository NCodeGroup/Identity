import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { fieldsOf } from '@ncodegroup/identity-test-support';
import { AppThemeProvider } from '@ncodegroup/identity-ui';
import { SecurityPage, type SecurityPageProps } from './SecurityPage.js';
import { LocaleProvider } from './i18n/LocaleContext.js';
import { en } from './i18n/en.js';

const phone = {
  credentialId: 'c1',
  name: 'Phone',
  kindName: 'Authenticator app',
  addedWhen: '2027-01-01T10:00:00Z',
  lastUsedWhen: '2027-01-02T10:00:00Z',
  isSuspended: false,
  isRegisteredElsewhere: false,
  remainingCodes: null,
};

function renderPage(props: Partial<SecurityPageProps>) {
  return render(
    <LocaleProvider pageLanguage="en">
      <AppThemeProvider>
        <SecurityPage
          antiforgeryToken="tok"
          factors={[]}
          kinds={[]}
          maxNameLength={40}
          {...props}
        />
      </AppThemeProvider>
    </LocaleProvider>,
  );
}

describe('SecurityPage', () => {
  it('shows the codes left', () => {
    renderPage({ factors: [{ ...phone, remainingCodes: 7 }] });

    expect(screen.getByText(en.security.recoveryCodesRemaining(7))).toBeInTheDocument();
  });

  it('points to recovery codes when none are held', () => {
    const { container } = renderPage({ factors: [phone], isMissingRecoveryCodes: true });

    expect(container.querySelector('#recovery-codes-missing')).toHaveTextContent(
      en.security.recoveryCodesMissing,
    );
    expect(screen.queryByText(en.security.recoveryCodesRemaining(7))).not.toBeInTheDocument();
  });

  it('says that there is no second factor and offers the kinds to add', () => {
    const { container } = renderPage({
      kinds: [{ kind: 'totp', displayName: 'Authenticator app' }],
    });

    expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent(en.security.title);
    expect(screen.getByText(en.security.empty)).toBeInTheDocument();
    const form = container.querySelector<HTMLFormElement>('#add-second-factor');
    expect(form).toHaveAttribute('action', '/account/security/enroll/begin');
    expect(form).toHaveAttribute('method', 'post');
    expect(fieldsOf(form!)).toEqual({ __RequestVerificationToken: 'tok', ui_locales: 'en' });
    expect(screen.getByRole('button', { name: 'Authenticator app' })).toHaveValue('totp');
    expect(screen.getByRole('link', { name: en.security.back })).toHaveAttribute(
      'href',
      '/account/',
    );
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('lists a second factor with its moments and a form that removes it', () => {
    const { container } = renderPage({ factors: [phone] });

    expect(screen.getByText('Phone')).toBeInTheDocument();
    const added = new Date(phone.addedWhen).toLocaleString('en');
    const lastUsed = new Date(phone.lastUsedWhen).toLocaleString('en');
    expect(screen.getByText(`${en.security.added}: ${added}`)).toBeInTheDocument();
    expect(screen.getByText(`${en.security.lastUsed}: ${lastUsed}`)).toBeInTheDocument();
    const form = container.querySelector<HTMLFormElement>(
      '#second-factors form[action$="/remove"]',
    );
    expect(form).toHaveAttribute('action', '/account/security/remove');
    expect(form).toHaveAttribute('method', 'post');
    expect(fieldsOf(form!)).toEqual({
      __RequestVerificationToken: 'tok',
      ui_locales: 'en',
      credential_id: 'c1',
    });
    expect(screen.getByRole('button', { name: 'Remove: Phone' })).toHaveAttribute('type', 'submit');
    expect(screen.queryByText(en.security.empty)).not.toBeInTheDocument();
    expect(container.querySelector('#add-second-factor')).toBeNull();
  });

  it('limits the name of a second factor to the length it is given', () => {
    renderPage({ factors: [phone], maxNameLength: 25 });

    expect(screen.getByRole('textbox', { name: en.security.name })).toHaveAttribute(
      'maxlength',
      '25',
    );
  });

  it('says that a second factor was never used and is suspended', () => {
    renderPage({ factors: [{ ...phone, addedWhen: null, lastUsedWhen: null, isSuspended: true }] });

    expect(
      screen.getByText(`${en.security.lastUsed}: ${en.security.neverUsed}`),
    ).toBeInTheDocument();
    expect(screen.getByRole('alert')).toHaveTextContent(en.security.suspended);
    expect(screen.queryByText(new RegExp(`^${en.security.added}:`))).not.toBeInTheDocument();
  });

  it.each([
    [{ status: 'enrolled' }, en.security.enrolled],
    [{ status: 'removed' }, en.security.removed],
    [{ errorMessage: 'An error' }, 'An error'],
  ])('reports %o', (props, message) => {
    renderPage(props);

    expect(screen.getByRole('alert')).toHaveTextContent(message);
  });

  it('names the tenant in its heading', () => {
    renderPage({ productName: 'Acme' });

    expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent(
      en.security.titleFor('Acme'),
    );
  });

  it('offers the rename of a factor', () => {
    const { container } = renderPage({
      factors: [{ ...phone, isRegisteredElsewhere: true }],
      status: 'renamed',
    });

    expect(screen.getByText(en.security.renamed)).toBeInTheDocument();
    expect(screen.getByText(en.security.otherAddress)).toBeInTheDocument();
    const form = container
      .querySelector<HTMLInputElement>('input[name="name"]')!
      .closest<HTMLFormElement>('form')!;
    expect(form).toHaveAttribute('action', '/account/security/rename');
    expect(fieldsOf(form)).toEqual({
      __RequestVerificationToken: 'tok',
      ui_locales: 'en',
      credential_id: 'c1',
      name: 'Phone',
    });
    expect(screen.getByRole('button', { name: en.security.rename })).toBeInTheDocument();
  });
});
