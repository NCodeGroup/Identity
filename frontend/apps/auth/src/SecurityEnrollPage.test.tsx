import { afterEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { fieldsOf } from '@ncodegroup/identity-test-support';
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
  webauthnOptions: null,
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
    expect(fieldsOf(container)).toEqual({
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

  describe('with the options of a passkey', () => {
    const passkey = {
      ...setup,
      kind: 'passkey',
      kindName: 'Passkey',
      setupUri: '',
      setupKey: '',
      webauthnOptions: JSON.stringify({
        challenge: 'AQID',
        rp: { name: 'Acme' },
        user: { id: 'BAUG', name: 'alice', displayName: 'alice' },
        pubKeyCredParams: [{ type: 'public-key', alg: -7 }],
      }),
    };

    afterEach(() => {
      vi.unstubAllGlobals();
    });

    function stubBrowser(create: () => Promise<unknown>) {
      vi.stubGlobal('PublicKeyCredential', class {});
      Object.defineProperty(navigator, 'credentials', { value: { create }, configurable: true });
    }

    const credential = {
      rawId: new Uint8Array([1, 2, 3]).buffer,
      type: 'public-key',
      authenticatorAttachment: null,
      response: {
        clientDataJSON: new Uint8Array([4]).buffer,
        attestationObject: new Uint8Array([5]).buffer,
      },
      getClientExtensionResults: () => ({}),
    };

    it('creates a passkey and posts its response', async () => {
      const create = vi.fn().mockResolvedValue(credential);
      stubBrowser(create);
      const submit = vi.spyOn(HTMLFormElement.prototype, 'submit').mockImplementation(() => {});
      const { container } = renderPage({ setup: passkey });

      fireEvent.click(screen.getByRole('button', { name: en.security.passkeyCreate }));

      await waitFor(() => expect(submit).toHaveBeenCalledOnce());
      expect(create).toHaveBeenCalledOnce();
      const posted = JSON.parse(fieldsOf(container).code as string) as { id: string; type: string };
      expect(posted).toMatchObject({ id: 'AQID', type: 'public-key' });
      expect(fieldsOf(container)).toMatchObject({
        kind: 'passkey',
        flow: 'flow-1',
        name: 'Passkey',
      });
      expect(container.querySelector('#setup-key')).not.toBeInTheDocument();
      submit.mockRestore();
    });

    it('shows the failure when the browser refuses', async () => {
      stubBrowser(() => Promise.reject(new Error('refused')));
      const submit = vi.spyOn(HTMLFormElement.prototype, 'submit').mockImplementation(() => {});
      renderPage({ setup: passkey });

      fireEvent.click(screen.getByRole('button', { name: en.security.passkeyCreate }));

      expect(await screen.findByText(en.security.passkeyFailed)).toBeInTheDocument();
      expect(submit).not.toHaveBeenCalled();
      submit.mockRestore();
    });

    it('shows the failure when the browser answers no credential', async () => {
      stubBrowser(() => Promise.resolve(null));
      const submit = vi.spyOn(HTMLFormElement.prototype, 'submit').mockImplementation(() => {});
      renderPage({ setup: passkey });

      fireEvent.click(screen.getByRole('button', { name: en.security.passkeyCreate }));

      expect(await screen.findByText(en.security.passkeyFailed)).toBeInTheDocument();
      expect(submit).not.toHaveBeenCalled();
      submit.mockRestore();
    });

    it('shows the error the host sent above the passkey', () => {
      stubBrowser(() => Promise.resolve(credential));
      renderPage({ setup: passkey, errorMessage: 'An error' });

      expect(screen.getByRole('alert')).toHaveTextContent('An error');
    });

    it('posts to the action it is given and offers no link back', () => {
      stubBrowser(() => Promise.resolve(credential));
      const { container } = renderPage({ setup: passkey, action: '/account/login/enroll/setup' });

      expect(container.querySelector('form')).toHaveAttribute(
        'action',
        '/account/login/enroll/setup',
      );
      expect(screen.queryByRole('link', { name: en.security.title })).not.toBeInTheDocument();
      expect(screen.queryByRole('button', { name: en.security.title })).not.toBeInTheDocument();
    });

    it('disables the button when the browser has no passkeys', () => {
      vi.stubGlobal('PublicKeyCredential', undefined);
      renderPage({ setup: passkey });

      expect(screen.getByText(en.security.passkeyUnsupported)).toBeInTheDocument();
      expect(screen.getByRole('button', { name: en.security.passkeyCreate })).toBeDisabled();
    });
  });
});
