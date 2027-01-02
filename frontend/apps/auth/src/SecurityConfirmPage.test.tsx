import { afterEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { fieldsOf } from '@ncodegroup/identity-test-support';
import { AppThemeProvider } from '@ncodegroup/identity-ui';
import { SecurityConfirmPage, type SecurityConfirmPageProps } from './SecurityConfirmPage.js';
import { LocaleProvider } from './i18n/LocaleContext.js';
import { en } from './i18n/en.js';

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
    expect(fieldsOf(form!)).toEqual({ ...commonFields, password: 'typed' });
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

  describe('with the options of a passkey', () => {
    const options = JSON.stringify({ challenge: 'AQID', rpId: 'example.com' });
    const credential = {
      rawId: new Uint8Array([1, 2, 3]).buffer,
      type: 'public-key',
      authenticatorAttachment: null,
      response: {
        clientDataJSON: new Uint8Array([4]).buffer,
        authenticatorData: new Uint8Array([5]).buffer,
        signature: new Uint8Array([6]).buffer,
        userHandle: null,
      },
      getClientExtensionResults: () => ({}),
    };

    afterEach(() => {
      vi.unstubAllGlobals();
    });

    function stubBrowser(get: () => Promise<unknown>) {
      vi.stubGlobal('PublicKeyCredential', class {});
      Object.defineProperty(navigator, 'credentials', {
        value: { get, create: vi.fn() },
        configurable: true,
      });
    }

    it('confirms with a passkey', async () => {
      const get = vi.fn().mockResolvedValue(credential);
      stubBrowser(get);
      const submit = vi.spyOn(HTMLFormElement.prototype, 'submit').mockImplementation(() => {});
      const { container } = renderPage({ asksForCode: true, webauthnOptions: options });

      expect(screen.getByText(en.secondFactor.passkeyPrompt)).toBeInTheDocument();
      fireEvent.click(screen.getByRole('button', { name: en.secondFactor.usePasskey }));

      await waitFor(() => expect(submit).toHaveBeenCalledOnce());
      expect(get).toHaveBeenCalledOnce();
      const posted = JSON.parse(fieldsOf(container).code as string) as { id: string };
      expect(posted).toMatchObject({ id: 'AQID', type: 'public-key' });
      submit.mockRestore();
    });

    it('shows the failure when the browser refuses', async () => {
      stubBrowser(() => Promise.reject(new Error('refused')));
      const submit = vi.spyOn(HTMLFormElement.prototype, 'submit').mockImplementation(() => {});
      renderPage({ asksForCode: true, webauthnOptions: options });

      fireEvent.click(screen.getByRole('button', { name: en.secondFactor.usePasskey }));

      expect(await screen.findByText(en.security.passkeyFailed)).toBeInTheDocument();
      expect(submit).not.toHaveBeenCalled();
      submit.mockRestore();
    });

    it('shows the failure when the browser answers no credential', async () => {
      stubBrowser(() => Promise.resolve(null));
      const submit = vi.spyOn(HTMLFormElement.prototype, 'submit').mockImplementation(() => {});
      renderPage({ asksForCode: true, webauthnOptions: options });

      fireEvent.click(screen.getByRole('button', { name: en.secondFactor.usePasskey }));

      expect(await screen.findByText(en.security.passkeyFailed)).toBeInTheDocument();
      expect(submit).not.toHaveBeenCalled();
      submit.mockRestore();
    });

    it('disables the button when the browser has no passkeys', () => {
      vi.stubGlobal('PublicKeyCredential', undefined);
      renderPage({ asksForCode: true, webauthnOptions: options });

      expect(screen.getByText(en.security.passkeyUnsupported)).toBeInTheDocument();
      expect(screen.getByRole('button', { name: en.secondFactor.usePasskey })).toBeDisabled();
    });
  });
});
