import { describe, expect, it, beforeEach, vi } from 'vitest';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { Provider } from 'react-redux';
import { createAppStore } from '@ncodegroup/identity-store';
import type { ConnectionResource } from '@ncodegroup/identity-api';
import type { BffRuntimeConfig } from '@ncodegroup/identity-config';
import { ConnectionDetailPage } from './ConnectionDetailPage.js';

const runtime: BffRuntimeConfig = {
  kind: 'bff',
  apiBaseUrl: 'https://api.test',
  bff: { basePath: '/bff', antiforgeryHeader: { name: 'X-CSRF', value: '1' } },
  features: {},
};

const connection: ConnectionResource = {
  tenantId: 'acme',
  connectionId: 'c-local',
  concurrencyToken: 'k1',
  name: 'local',
  displayName: 'Username and password',
  strategy: 'local',
  isSystem: false,
  isEnabled: true,
  hasDependents: false,
  options: { store: 'default' },
};

function renderPage(onBack = vi.fn(), shown: ConnectionResource = connection) {
  const store = createAppStore({ config: { runtime } });
  render(
    <Provider store={store}>
      <ConnectionDetailPage tenantId="acme" connection={shown} onBack={onBack} />
    </Provider>,
  );
  return onBack;
}

function jsonResponse(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'content-type': 'application/json' },
  });
}

type Call = { readonly url: string; readonly method: string; readonly body: string };

function installFetch(handler: (url: string, method: string) => Response) {
  const calls: Call[] = [];
  const fetchMock = vi.fn(async (input: RequestInfo | URL) => {
    const request = input as Request;
    calls.push({
      url: request.url,
      method: request.method,
      body: request.method === 'GET' ? '' : await request.clone().text(),
    });
    return handler(request.url, request.method);
  });
  vi.stubGlobal('fetch', fetchMock);
  return calls;
}

const base = '/api/tenants/acme/connections/c-local';

describe('ConnectionDetailPage', () => {
  beforeEach(() => {
    vi.restoreAllMocks();
  });

  it('shows the connection and calls back to the list', () => {
    installFetch(() => jsonResponse({}));
    const onBack = renderPage();

    expect(screen.getByText('Username and password')).toBeInTheDocument();
    fireEvent.click(screen.getByTestId('connection-detail-back'));
    expect(onBack).toHaveBeenCalledTimes(1);
  });

  it('saves the general fields as an If-Match JSON Patch', async () => {
    const calls = installFetch((url, method) => {
      if (url.endsWith(base) && method === 'PATCH') {
        return new Response(null, { status: 204 });
      }
      throw new Error(`Unexpected ${method} ${url}`);
    });
    renderPage();

    expect(screen.getByTestId('connection-detail-store')).toHaveValue('default');
    expect(screen.getByTestId('connection-detail-store')).toBeDisabled();
    fireEvent.change(screen.getByTestId('connection-detail-display-name'), {
      target: { value: 'Staff' },
    });
    fireEvent.click(screen.getByTestId('connection-general-save'));

    expect(await screen.findByTestId('connection-general-saved')).toBeInTheDocument();
    const patch = calls.find((c) => c.method === 'PATCH');
    expect(JSON.parse(patch?.body ?? '[]')).toEqual([
      { op: 'replace', path: '/displayName', value: 'Staff' },
      { op: 'replace', path: '/isEnabled', value: true },
      { op: 'replace', path: '/options', value: { store: 'default' } },
    ]);
  });

  it('saves the enabled switch as disabled', async () => {
    const calls = installFetch((url, method) => {
      if (url.endsWith(base) && method === 'PATCH') {
        return new Response(null, { status: 204 });
      }
      throw new Error(`Unexpected ${method} ${url}`);
    });
    renderPage();

    fireEvent.click(screen.getByRole('switch', { name: 'Enabled' }));
    fireEvent.click(screen.getByTestId('connection-general-save'));

    expect(await screen.findByTestId('connection-general-saved')).toBeInTheDocument();
    const patch = calls.find((c) => c.method === 'PATCH');
    expect(JSON.parse(patch?.body ?? '[]')).toContainEqual({
      op: 'replace',
      path: '/isEnabled',
      value: false,
    });
  });

  it('shows a save failure on the general tab', async () => {
    installFetch(() => jsonResponse({ title: 'Conflict', detail: 'Stale token.' }, 412));
    renderPage();

    fireEvent.click(screen.getByTestId('connection-general-save'));

    expect(await screen.findByTestId('connection-general-error')).toBeInTheDocument();
  });

  it('saves edited connection settings as a JSON Patch diff beside the effective settings and limits', async () => {
    const calls = installFetch((url, method) => {
      if (url.endsWith(`${base}/settings`) && method === 'PATCH') {
        return new Response(null, { status: 204 });
      }
      if (url.endsWith(`${base}/settings/limits`)) {
        return jsonResponse({ names: [], canChange: true });
      }
      if (url.endsWith(`${base}/settings`)) {
        return jsonResponse({
          tenantId: 'acme',
          connectionId: 'c-local',
          concurrencyToken: 'sc9',
          settings: { a: 1 },
        });
      }
      if (url.endsWith(`${base}/effective-settings`)) {
        return jsonResponse({ settings: { a: 1, password_min_length: 8 } });
      }
      throw new Error(`Unexpected ${method} ${url}`);
    });
    renderPage();

    fireEvent.click(screen.getByTestId('connection-tab-settings'));
    const editor = await screen.findByTestId('settings-json');
    await waitFor(() =>
      expect(screen.getByTestId('effective-settings-json')).toHaveValue(
        JSON.stringify({ a: 1, password_min_length: 8 }, null, 2),
      ),
    );
    fireEvent.change(editor, { target: { value: '{"a": 2}' } });
    fireEvent.click(screen.getByTestId('settings-save'));

    await waitFor(() => {
      const patch = calls.find((c) => c.method === 'PATCH');
      expect(patch?.url).toBe(`https://api.test${base}/settings`);
      expect(JSON.parse(patch?.body ?? '[]')).toEqual([{ op: 'replace', path: '/a', value: 2 }]);
    });
  });

  describe('credentials', () => {
    const oidc: ConnectionResource = {
      ...connection,
      strategy: 'oidc',
      options: { issuer: 'https://idp.example.com', client_id: 'web' },
    };
    const secretBase = {
      keyId: 'x',
      concurrencyToken: 't',
      createdWhen: '2026-01-02T03:04:05Z',
      activatesWhen: '2026-01-02T03:04:05Z',
      retiresWhen: '2099-01-01T00:00:00Z',
      expiresWhen: '2099-01-01T00:00:00Z',
      managedBy: null,
      isVerifier: false,
      remoteKeyProvider: null,
    };
    const sharedSecret = {
      ...secretBase,
      secretId: 's1',
      use: null,
      algorithm: null,
      secretType: 'symmetric',
      keySizeBits: 256,
    };
    const keyPair = {
      ...secretBase,
      secretId: 's2',
      use: 'sig',
      algorithm: 'PS256',
      secretType: 'rsa',
      keySizeBits: 2048,
    };
    const secretsUrl = `${base}/secrets`;

    const setField = (id: string, value: string) =>
      fireEvent.change(document.getElementById(id) as HTMLInputElement, { target: { value } });

    const installSecrets = (
      handler: (url: string, method: string) => Response | undefined = () => undefined,
    ) =>
      installFetch((url, method) => {
        const answer = handler(url, method);
        if (answer) {
          return answer;
        }
        if (url.endsWith(secretsUrl) && method === 'GET') {
          return jsonResponse({
            tenantId: 'acme',
            connectionId: 'c-local',
            concurrencyToken: 'k',
            secrets: [sharedSecret, keyPair],
          });
        }
        return jsonResponse({ ...keyPair, secretId: 'new' }, 201);
      });

    const openCredentials = async () => {
      fireEvent.click(screen.getByTestId('connection-tab-credentials'));
      await screen.findByTestId('connection-credential-row-s1');
    };

    it('shows no credentials tab for a local connection', () => {
      installFetch(() => jsonResponse({}));
      renderPage();

      expect(screen.queryByTestId('connection-tab-credentials')).not.toBeInTheDocument();
    });

    it('lists the credentials of an oidc connection', async () => {
      installSecrets();
      renderPage(vi.fn(), oidc);

      await openCredentials();

      expect(screen.getByTestId('connection-credential-row-s2')).toBeInTheDocument();
    });

    it('stores a shared secret', async () => {
      const calls = installSecrets();
      renderPage(vi.fn(), oidc);
      await openCredentials();

      setField('connection-credential-expires', '2030-01-02T03:04');
      setField('connection-shared-secret', 'hunter2');
      fireEvent.click(document.getElementById('connection-store-secret') as HTMLButtonElement);

      await waitFor(() => expect(calls.some((c) => c.method === 'POST')).toBe(true));
      const post = calls.find((c) => c.method === 'POST');
      expect(post?.url).toBe(`https://api.test${secretsUrl}/shared`);
      expect(JSON.parse(post?.body ?? '{}')).toEqual({
        value: 'hunter2',
        expiresWhen: new Date('2030-01-02T03:04').toISOString(),
      });
    });

    it('generates a key pair', async () => {
      const calls = installSecrets();
      renderPage(vi.fn(), oidc);
      await openCredentials();

      setField('connection-credential-expires', '2030-01-02T03:04');
      fireEvent.click(document.getElementById('connection-generate-key-pair') as HTMLButtonElement);

      await waitFor(() => expect(calls.some((c) => c.method === 'POST')).toBe(true));
      const post = calls.find((c) => c.method === 'POST');
      expect(post?.url).toBe(`https://api.test${secretsUrl}`);
      expect(JSON.parse(post?.body ?? '{}')).toEqual({
        secretType: 'rsa',
        keySizeBits: 2048,
        curve: null,
        use: 'sig',
        algorithm: 'PS256',
        expiresWhen: new Date('2030-01-02T03:04').toISOString(),
      });
    });

    it('rotates a credential', async () => {
      const calls = installSecrets();
      renderPage(vi.fn(), oidc);
      await openCredentials();

      fireEvent.click(screen.getByTestId('connection-credential-rotate-s1'));
      setField('connection-rotate-secret', 'next');
      setField('connection-rotate-expires', '2031-01-02T03:04');
      fireEvent.click(screen.getByTestId('connection-rotate-accept'));

      await waitFor(() => expect(calls.some((c) => c.method === 'POST')).toBe(true));
      const post = calls.find((c) => c.method === 'POST');
      expect(post?.url).toBe(`https://api.test${secretsUrl}/s1/rotate`);
      expect(JSON.parse(post?.body ?? '{}')).toEqual({
        value: 'next',
        expiresWhen: new Date('2031-01-02T03:04').toISOString(),
      });
    });

    it('deletes a credential', async () => {
      const calls = installSecrets(() => undefined);
      renderPage(vi.fn(), oidc);
      await openCredentials();

      fireEvent.click(screen.getByTestId('connection-credential-delete-s1'));
      fireEvent.click(screen.getByTestId('confirm-accept'));

      await waitFor(() => expect(calls.some((c) => c.method === 'DELETE')).toBe(true));
      expect(calls.find((c) => c.method === 'DELETE')?.url).toBe(
        `https://api.test${secretsUrl}/s1`,
      );
    });

    it('exports the public key of a key pair', async () => {
      const calls = installSecrets((url) =>
        url.endsWith(`${secretsUrl}/s2/public-key`)
          ? jsonResponse({
              secretId: 's2',
              secretType: 'rsa',
              jwk: { kty: 'RSA' },
              pem: '-----BEGIN PUBLIC KEY-----\nMIIB\n-----END PUBLIC KEY-----',
            })
          : undefined,
      );
      renderPage(vi.fn(), oidc);
      await openCredentials();

      fireEvent.click(screen.getByTestId('connection-credential-public-key-s2'));

      expect(await screen.findByText(/BEGIN PUBLIC KEY/)).toBeInTheDocument();
      expect(calls.some((c) => c.url.endsWith(`${secretsUrl}/s2/public-key`))).toBe(true);
    });

    it('shows the message of a refused call', async () => {
      installSecrets((_url, method) =>
        method === 'DELETE'
          ? jsonResponse({ title: 'Conflict', detail: 'The credential is in use.' }, 409)
          : undefined,
      );
      renderPage(vi.fn(), oidc);
      await openCredentials();

      fireEvent.click(screen.getByTestId('connection-credential-delete-s1'));
      fireEvent.click(screen.getByTestId('confirm-accept'));

      expect(await screen.findByTestId('connection-credentials-error')).toHaveTextContent(
        'The credential is in use.',
      );
    });
  });
});
