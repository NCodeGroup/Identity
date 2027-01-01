import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { AppThemeProvider } from '@ncodegroup/identity-ui';
import { SecurityPage, type SecurityPageProps } from './SecurityPage.js';
import { LocaleProvider } from './i18n/LocaleContext.js';
import { en } from './i18n/en.js';

/** The fields a form posts, with the values it holds. */
function fieldsOf(form: HTMLFormElement | null): Record<string, string> {
  return Object.fromEntries(
    Array.from(form?.querySelectorAll('input') ?? []).map((input) => [input.name, input.value]),
  );
}

const phone = {
  credentialId: 'c1',
  name: 'Phone',
  kindName: 'Authenticator app',
  addedWhen: '2027-01-01T10:00:00Z',
  lastUsedWhen: '2027-01-02T10:00:00Z',
  isSuspended: false,
};

function renderPage(props: Partial<SecurityPageProps>) {
  return render(
    <LocaleProvider pageLanguage="en">
      <AppThemeProvider>
        <SecurityPage antiforgeryToken="tok" factors={[]} kinds={[]} {...props} />
      </AppThemeProvider>
    </LocaleProvider>,
  );
}

describe('SecurityPage', () => {
  it('says that there is no second factor and offers the kinds to add', () => {
    const { container } = renderPage({
      kinds: [{ kind: 'totp', displayName: 'Authenticator app' }],
    });

    expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent(en.security.title);
    expect(screen.getByText(en.security.empty)).toBeInTheDocument();
    const form = container.querySelector<HTMLFormElement>('#add-second-factor');
    expect(form).toHaveAttribute('action', '/account/security/enroll/begin');
    expect(form).toHaveAttribute('method', 'post');
    expect(fieldsOf(form)).toEqual({ __RequestVerificationToken: 'tok', ui_locales: 'en' });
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
    const form = container.querySelector<HTMLFormElement>('#second-factors form');
    expect(form).toHaveAttribute('action', '/account/security/remove');
    expect(form).toHaveAttribute('method', 'post');
    expect(fieldsOf(form)).toEqual({
      __RequestVerificationToken: 'tok',
      ui_locales: 'en',
      credential_id: 'c1',
    });
    expect(screen.getByRole('button', { name: 'Remove: Phone' })).toHaveAttribute('type', 'submit');
    expect(screen.queryByText(en.security.empty)).not.toBeInTheDocument();
    expect(container.querySelector('#add-second-factor')).toBeNull();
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
});
