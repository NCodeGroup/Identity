import { describe, expect, it } from 'vitest';
import { render, screen } from '@testing-library/react';
import { AppThemeProvider } from '@ncodegroup/identity-ui';
import { SecurityEnrollPage, type SecurityEnrollPageProps } from './SecurityEnrollPage.js';
import { LocaleProvider } from './i18n/LocaleContext.js';
import { en } from './i18n/en.js';

const setup = {
  kind: 'totp',
  flow: 'flow-1',
  kindName: 'Authenticator app',
  setupKey: 'ABCD EFGH',
  setupUri: 'otpauth://totp/Acme:alice?secret=ABCDEFGH&issuer=Acme',
  maxNameLength: 40,
};

function renderPage(props: Partial<SecurityEnrollPageProps>) {
  return render(
    <LocaleProvider pageLanguage="en">
      <AppThemeProvider>
        <SecurityEnrollPage antiforgeryToken="tok" setup={setup} {...props} />
      </AppThemeProvider>
    </LocaleProvider>,
  );
}

describe('SecurityEnrollPage', () => {
  it('draws the setup address as a black-on-white QR code with its quiet zone', () => {
    renderPage({});

    const code = screen.getByRole('img', { name: en.security.qrCode });
    const [background, modules] = Array.from(code.querySelectorAll('path'));
    expect(background).toHaveAttribute('fill', '#ffffff');
    expect(modules).toHaveAttribute('fill', '#000000');
    // The code's first module, at the corner of the finder pattern, starts after the quiet zone of 4 modules.
    expect(modules?.getAttribute('d')).toMatch(/^M4[ ,]4/);
  });

  it('shows the secret as a setup key and as a link that opens an authenticator app', () => {
    const { container } = renderPage({});

    expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent('Authenticator app');
    expect(container.querySelector('#setup-key')).toHaveTextContent('ABCD EFGH');
    expect(screen.getByRole('link', { name: setup.setupUri })).toHaveAttribute(
      'href',
      setup.setupUri,
    );
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('posts the confirming code and a name the end-user can change', () => {
    const { container } = renderPage({ errorMessage: 'An error' });

    expect(screen.getByRole('alert')).toHaveTextContent('An error');
    const form = container.querySelector('form');
    expect(form).toHaveAttribute('action', '/account/security/enroll');
    expect(form).toHaveAttribute('method', 'post');
    const fields = Array.from(container.querySelectorAll('input')).map((input) => [
      input.name,
      input.value,
    ]);
    expect(Object.fromEntries(fields)).toEqual({
      __RequestVerificationToken: 'tok',
      ui_locales: 'en',
      kind: 'totp',
      flow: 'flow-1',
      code: '',
      name: 'Authenticator app',
    });
    const code = screen.getByLabelText(new RegExp(`^${en.signInCode.code}`));
    expect(code).toHaveAttribute('inputmode', 'numeric');
    expect(code).toHaveFocus();
    expect(screen.getByLabelText(en.security.name)).toHaveAttribute('maxlength', '40');
  });
});
