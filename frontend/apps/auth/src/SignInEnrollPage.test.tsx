import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import { AppThemeProvider } from '@ncodegroup/identity-ui';
import { SignInEnrollPage } from './SignInEnrollPage.js';
import { LocaleProvider } from './i18n/LocaleContext.js';
import { en } from './i18n/en.js';

const kinds = [
  { kind: 'totp', displayName: 'Authenticator app' },
  { kind: 'passkey', displayName: 'Passkey' },
];

function renderPage() {
  return render(
    <LocaleProvider pageLanguage="en">
      <AppThemeProvider>
        <SignInEnrollPage antiforgeryToken="tok" kinds={kinds} />
      </AppThemeProvider>
    </LocaleProvider>,
  );
}

describe('SignInEnrollPage', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('offers each kind to enroll', () => {
    vi.stubGlobal('PublicKeyCredential', class {});
    Object.defineProperty(navigator, 'credentials', {
      configurable: true,
      value: { create: vi.fn() },
    });
    const { container } = renderPage();

    expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent(en.security.add);
    expect(screen.getByText(en.security.enrollRequiredPrompt)).toBeInTheDocument();
    const form = container.querySelector('form');
    expect(form).toHaveAttribute('action', '/account/login/enroll');
    expect(form).toHaveAttribute('method', 'post');
    expect(container.querySelector('input[name="__RequestVerificationToken"]')).toHaveValue('tok');
    const buttons = screen.getAllByRole<HTMLButtonElement>('button');
    expect(buttons.map(({ name, type, value }) => [name, type, value])).toEqual([
      ['kind', 'submit', 'totp'],
      ['kind', 'submit', 'passkey'],
    ]);
  });

  it('hides the passkey without WebAuthn', () => {
    vi.stubGlobal('PublicKeyCredential', undefined);
    renderPage();

    const buttons = screen.getAllByRole<HTMLButtonElement>('button');
    expect(buttons.map((button) => button.value)).toEqual(['totp']);
  });
});
