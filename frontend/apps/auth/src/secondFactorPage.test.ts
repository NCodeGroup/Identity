import { describe, expect, it } from 'vitest';
import { EMPTY_SECOND_FACTOR_PAGE, readSecondFactorPage } from './secondFactorPage.js';

// The markup is what `InteractiveAuthenticationPageRenderer` writes for each page.
function pageOf(html: string): HTMLElement {
  const container = document.createElement('div');
  container.innerHTML = html;
  return container;
}

describe('readSecondFactorPage', () => {
  it('reads an empty state from any other page', () => {
    expect(readSecondFactorPage(pageOf('<form><input id="username"></form>'))).toEqual(
      EMPTY_SECOND_FACTOR_PAGE,
    );
  });

  it('reads the second factors and the kinds of the security page', () => {
    const page = readSecondFactorPage(
      pageOf(`<main id="security"><h1>Sign-in security</h1><ul id="second-factors">
        <li data-credential-id="c1"><strong>Phone</strong> <span>Authenticator app</span><br>Added:
          <time data-moment="added" datetime="2027-01-01T10:00:00Z">2027-01-01</time><br>Last used:
          <time data-moment="last-used" datetime="2027-01-02T10:00:00Z">2027-01-02</time>
          <form class="rename" method="post" action="security/rename"><input name="name" type="text" maxlength="64"
            value="Phone"><button type="submit">Rename</button></form>
          <form method="post" action="security/remove"><button type="submit">Remove</button></form></li>
        <li data-credential-id="c2" data-suspended></li></ul>
        <form id="add-second-factor" method="post" action="security/enroll/begin">
          <p><button name="kind" type="submit" value="totp">Authenticator app</button></p>
          <p hidden><button name="kind" type="submit" value="passkey">Passkey</button></p></form></main>`),
    );

    expect(page.factors).toEqual([
      {
        credentialId: 'c1',
        name: 'Phone',
        kindName: 'Authenticator app',
        addedWhen: '2027-01-01T10:00:00Z',
        lastUsedWhen: '2027-01-02T10:00:00Z',
        isSuspended: false,
        isRegisteredElsewhere: false,
        remainingCodes: null,
      },
      {
        credentialId: 'c2',
        name: '',
        kindName: '',
        addedWhen: null,
        lastUsedWhen: null,
        isSuspended: true,
        isRegisteredElsewhere: false,
        remainingCodes: null,
      },
    ]);
    expect(page.kinds).toEqual([
      { kind: 'totp', displayName: 'Authenticator app' },
      { kind: 'passkey', displayName: 'Passkey' },
    ]);
    expect(page.renameMaxNameLength).toBe(64);
    expect(page.setup).toBeNull();
  });

  it('reads the recovery codes, the codes left and the missing notice', () => {
    const shown = readSecondFactorPage(
      pageOf(`<main id="recovery-codes-page"><h1>Recovery codes</h1><p>Save them.</p>
        <ol id="recovery-codes"><li><code>aaaa-1111</code></li><li><code>bbbb-2222</code></li></ol></main>`),
    );
    expect(shown.recoveryCodes).toEqual(['aaaa-1111', 'bbbb-2222']);
    expect(shown.recoveryCodesKindName).toBe('Recovery codes');
    expect(shown.isMissingRecoveryCodes).toBe(false);

    const listed = readSecondFactorPage(
      pageOf(`<main><ul id="second-factors"><li data-credential-id="c1"><strong>Codes</strong>
        <span>Recovery codes</span><br><span data-remaining-codes="7">7 recovery codes left</span></li></ul>
        <p id="recovery-codes-missing">None.</p></main>`),
    );
    expect(listed.renameMaxNameLength).toBe(0);
    expect(listed.recoveryCodes).toEqual([]);
    expect(listed.factors[0]?.remainingCodes).toBe(7);
    expect(listed.isMissingRecoveryCodes).toBe(true);
  });

  it('reads what the confirmation page asks for and where it returns to', () => {
    const password = readSecondFactorPage(
      pageOf(`<form><input type="hidden" name="ReturnUrl" value="/acme/account/security">
        <button id="confirm-password"></button></form>`),
    );
    const code = readSecondFactorPage(pageOf('<form><button id="confirm-code"></button></form>'));

    expect(password).toMatchObject({
      asksForPassword: true,
      asksForCode: false,
      returnUrl: '/acme/account/security',
    });
    expect(code).toMatchObject({ asksForPassword: false, asksForCode: true, returnUrl: '' });
  });

  it('reads whether the sign-in code is delivered and where the other kinds are', () => {
    const page = readSecondFactorPage(
      pageOf('<button id="resend"></button><a id="other-kinds" href="login/second-factor">x</a>'),
    );

    expect(page).toMatchObject({ isDelivered: true, otherKindsHref: 'login/second-factor' });
  });

  it('reads what sets a second factor up', () => {
    const page = readSecondFactorPage(
      pageOf(`<h1>Authenticator app</h1><code id="setup-key">ABCD EFGH</code>
        <code id="setup-uri">otpauth://totp/a:b?secret=ABCDEFGH&amp;issuer=a</code>
        <form><input type="hidden" name="kind" value="totp">
        <input type="hidden" name="flow" value="flow-1">
        <input id="factor-name" name="name" maxlength="40" value="Authenticator app"></form>`),
    );

    expect(page.setup).toEqual({
      kind: 'totp',
      flow: 'flow-1',
      kindName: 'Authenticator app',
      setupKey: 'ABCD EFGH',
      setupUri: 'otpauth://totp/a:b?secret=ABCDEFGH&issuer=a',
      maxNameLength: 40,
      webauthnOptions: null,
    });
  });

  it('reads the kind and the assertion options of the sign-in code page', () => {
    const page = readSecondFactorPage(
      pageOf(`<main data-second-factor-kind="passkey"><div id="webauthn-options"
        data-webauthn-options='{"challenge":"abc"}' hidden></div></main>`),
    );

    expect(page).toMatchObject({ kind: 'passkey', webauthnOptions: '{"challenge":"abc"}' });
    expect(page.setup).toBeNull();
  });

  it('reads the registration options of a passkey and the flag of a passkey registered elsewhere', () => {
    const page = readSecondFactorPage(
      pageOf(`<h1>Passkey</h1><span id="webauthn-options" data-webauthn-options='{"challenge":"abc"}'></span>
        <form><input type="hidden" name="kind" value="passkey">
        <input type="hidden" name="flow" value="flow-1">
        <input id="factor-name" name="name" maxlength="40" value="Passkey"></form>
        <ul><li data-credential-id="c1" data-registered-elsewhere><strong>Key</strong><span>Passkey</span></li>
        <li data-credential-id="c2"><strong>Other</strong><span>Passkey</span></li></ul>`),
    );

    expect(page.setup).toEqual({
      kind: 'passkey',
      flow: 'flow-1',
      kindName: 'Passkey',
      setupKey: '',
      setupUri: '',
      maxNameLength: 40,
      webauthnOptions: '{"challenge":"abc"}',
    });
    expect(page.factors.map((factor) => factor.isRegisteredElsewhere)).toEqual([true, false]);
  });
});
