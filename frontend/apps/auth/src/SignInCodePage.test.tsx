import { afterEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { fieldsOf } from '@ncodegroup/identity-test-support';
import { AppThemeProvider } from '@ncodegroup/identity-ui';
import { SignInCodePage, type SignInCodePageProps } from './SignInCodePage.js';
import { en } from './i18n/en.js';

function renderPage(props: Partial<SignInCodePageProps>) {
  return render(
    <AppThemeProvider>
      <SignInCodePage antiforgeryToken="tok" isDelivered otherKindsHref={null} {...props} />
    </AppThemeProvider>,
  );
}

describe('SignInCodePage', () => {
  it('renders a native POST form with the code field and the antiforgery token', () => {
    const { container } = renderPage({ antiforgeryToken: 'tok' });

    const form = container.querySelector('form');
    expect(form?.getAttribute('action')).toBe('/account/login/code');
    expect(form?.getAttribute('method')).toBe('post');
    expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent(en.signInCode.title);
    expect(screen.getByText(en.signInCode.prompt)).toBeInTheDocument();

    const code = screen.getByLabelText(/^Code/);
    expect(code).toHaveAttribute('id', 'code');
    expect(code).toHaveAttribute('name', 'code');
    expect(code).toHaveAttribute('inputmode', 'numeric');
    expect(code).toHaveAttribute('autocomplete', 'one-time-code');
    expect(code).toHaveFocus();
    expect(code).toBeRequired();

    const token = container.querySelector(
      'input[name="__RequestVerificationToken"]',
    ) as HTMLInputElement | null;
    expect(token?.type).toBe('hidden');
    expect(token?.value).toBe('tok');
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('offers a verify button and a resend button that skips the form validation', () => {
    const { container } = renderPage({ antiforgeryToken: 'tok' });

    const verify = screen.getByRole('button', { name: en.signInCode.verify });
    expect(verify).toHaveAttribute('id', 'verify');
    expect(verify).toHaveAttribute('name', 'action');
    expect(verify).toHaveAttribute('value', 'verify');
    expect(verify).toHaveAttribute('type', 'submit');
    expect(verify).not.toHaveAttribute('formnovalidate');

    const resend = screen.getByRole('button', { name: en.signInCode.resend });
    expect(resend).toHaveAttribute('id', 'resend');
    expect(resend).toHaveAttribute('name', 'action');
    expect(resend).toHaveAttribute('value', 'resend');
    expect(resend).toHaveAttribute('type', 'submit');
    expect(resend).toHaveAttribute('formnovalidate');

    const buttons = [...container.querySelectorAll('button')];
    expect(buttons[0]).toBe(verify);
  });

  it('confirms that a new code was sent', () => {
    renderPage({ antiforgeryToken: 'tok', sent: true });

    expect(screen.getByRole('alert')).toHaveTextContent(en.signInCode.sent);
  });

  it('shows no confirmation when no code was sent', () => {
    renderPage({ antiforgeryToken: 'tok', sent: false });

    expect(screen.queryByText(en.signInCode.sent)).not.toBeInTheDocument();
  });

  it('shows the error message in an alert when one is provided', () => {
    renderPage({ antiforgeryToken: 'tok', errorMessage: 'The code is incorrect or has expired.' });

    expect(screen.getByRole('alert')).toHaveTextContent('The code is incorrect or has expired.');
  });

  it.each([
    ['null', { errorMessage: null }],
    ['empty', { errorMessage: '' }],
  ] as const)('shows no alert when the error message is %s', (_label, extra) => {
    renderPage({ antiforgeryToken: 'tok', ...extra });

    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('asks for the code of a second factor the host sends no code for, without a resend button', () => {
    const { container } = renderPage({ isDelivered: false });

    expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent(en.secondFactor.title);
    expect(screen.getByText(en.secondFactor.codePrompt)).toBeInTheDocument();
    expect(container.querySelector('#verify')).not.toBeNull();
    expect(container.querySelector('#resend')).toBeNull();
    expect(screen.queryByText(en.signInCode.prompt)).not.toBeInTheDocument();
  });

  it('links to the other kinds only when the account has some', () => {
    const { container, unmount } = renderPage({ otherKindsHref: 'login/second-factor' });
    expect(screen.getByRole('link', { name: en.secondFactor.chooserPrompt })).toHaveAttribute(
      'href',
      'login/second-factor',
    );
    unmount();

    renderPage({ otherKindsHref: null });
    expect(container.querySelector('#other-kinds')).toBeNull();
  });

  it('asks for a recovery code with a text field that is not numeric', () => {
    renderPage({ isDelivered: false, kind: 'recovery_code' });

    expect(screen.getByText(en.secondFactor.recoveryCodePrompt)).toBeInTheDocument();
    const code = screen.getByLabelText(/^Code/);
    expect(code).not.toHaveAttribute('inputmode');
    expect(code).toHaveAttribute('autocomplete', 'off');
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

    it('signs in with a passkey', async () => {
      const get = vi.fn().mockResolvedValue(credential);
      stubBrowser(get);
      const submit = vi.spyOn(HTMLFormElement.prototype, 'submit').mockImplementation(() => {});
      const { container } = renderPage({ kind: 'passkey', webauthnOptions: options });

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
      renderPage({ kind: 'passkey', webauthnOptions: options });

      fireEvent.click(screen.getByRole('button', { name: en.secondFactor.usePasskey }));

      expect(await screen.findByText(en.security.passkeyFailed)).toBeInTheDocument();
      expect(submit).not.toHaveBeenCalled();
      submit.mockRestore();
    });

    it('shows the failure when the browser answers no credential', async () => {
      stubBrowser(() => Promise.resolve(null));
      const submit = vi.spyOn(HTMLFormElement.prototype, 'submit').mockImplementation(() => {});
      renderPage({ kind: 'passkey', webauthnOptions: options });

      fireEvent.click(screen.getByRole('button', { name: en.secondFactor.usePasskey }));

      expect(await screen.findByText(en.security.passkeyFailed)).toBeInTheDocument();
      expect(submit).not.toHaveBeenCalled();
      submit.mockRestore();
    });

    it('disables the button when the browser has no passkeys', () => {
      vi.stubGlobal('PublicKeyCredential', undefined);
      renderPage({
        kind: 'passkey',
        webauthnOptions: options,
        otherKindsHref: 'login/second-factor',
      });

      expect(screen.getByText(en.security.passkeyUnsupported)).toBeInTheDocument();
      expect(screen.getByRole('button', { name: en.secondFactor.usePasskey })).toBeDisabled();
      expect(screen.getByRole('link', { name: en.secondFactor.chooserPrompt })).toBeInTheDocument();
    });
  });
});
