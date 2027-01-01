import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { AppThemeProvider } from '@ncodegroup/identity-ui';
import { SecurityConfirmPage, type SecurityConfirmPageProps } from './SecurityConfirmPage.js';
import { LocaleProvider } from './i18n/LocaleContext.js';
import { en } from './i18n/en.js';

/** The fields a form posts, with the values it holds. */
function fieldsOf(form: HTMLFormElement | null): Record<string, string> {
  return Object.fromEntries(
    Array.from(form?.querySelectorAll('input') ?? []).map((input) => [input.name, input.value]),
  );
}

const commonFields = {
  __RequestVerificationToken: 'tok',
  ui_locales: 'en',
  ReturnUrl: '/account/security',
};

function renderPage(props: Partial<SecurityConfirmPageProps>) {
  return render(
    <LocaleProvider pageLanguage="en">
      <AppThemeProvider>
        <SecurityConfirmPage
          antiforgeryToken="tok"
          returnUrl="/account/security"
          asksForPassword={false}
          asksForCode={false}
          kinds={[]}
          {...props}
        />
      </AppThemeProvider>
    </LocaleProvider>,
  );
}

describe('SecurityConfirmPage', () => {
  it('asks for the password and keeps what was typed before the bundle loaded', () => {
    const { container } = renderPage({ asksForPassword: true, carriedPassword: 'typed' });

    const password = screen.getByLabelText(new RegExp(`^${en.login.password}`));
    expect(password).toHaveAttribute('type', 'password');
    expect(password).toHaveAttribute('autocomplete', 'current-password');
    expect(password).toHaveFocus();
    expect(container.querySelectorAll('form')).toHaveLength(1);
    const form = container.querySelector('form');
    expect(form).toHaveAttribute('action', '/account/security/confirm');
    expect(form).toHaveAttribute('method', 'post');
    expect(fieldsOf(form)).toEqual({ ...commonFields, password: 'typed' });
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('asks for the code of a second factor and offers the other kinds', () => {
    const { container } = renderPage({
      asksForCode: true,
      kinds: [{ kind: 'passkey', displayName: 'Passkey' }],
      errorMessage: 'An error',
    });

    expect(screen.getByRole('alert')).toHaveTextContent('An error');
    expect(screen.getByLabelText(new RegExp(`^${en.signInCode.code}`))).toHaveAttribute(
      'autocomplete',
      'one-time-code',
    );
    const [codeForm, kindForm] = Array.from(container.querySelectorAll('form'));
    expect(fieldsOf(codeForm!)).toEqual({ ...commonFields, code: '' });
    expect(fieldsOf(kindForm!)).toEqual(commonFields);
    expect(screen.getByRole('button', { name: 'Passkey' })).toHaveValue('passkey');
    expect(container.querySelector('#password')).toBeNull();
  });

  it('links back to the security page', () => {
    renderPage({});

    expect(screen.getByRole('link', { name: en.security.title })).toHaveAttribute(
      'href',
      '/account/security',
    );
  });
});
