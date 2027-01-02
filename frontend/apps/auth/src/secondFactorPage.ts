import { FLOW_FIELD, KIND_FIELD, RETURN_URL_FIELD } from './params.js';

/** A second factor the security page lists. */
export type ServerSecondFactor = {
  /** The identifier the form that removes it posts. */
  readonly credentialId: string;
  /** The name the end-user gave it. */
  readonly name: string;
  /** The name of its kind, in the language of the page. */
  readonly kindName: string;
  /** The instant it was added, as an ISO 8601 text, or `null` when the page shows none. */
  readonly addedWhen: string | null;
  /** The instant it last completed a sign-in, as an ISO 8601 text, or `null` when it never did. */
  readonly lastUsedWhen: string | null;
  /** Whether too many wrong codes suspended it. */
  readonly isSuspended: boolean;
  /** Whether it is a passkey registered for another address of the service, which this address cannot use. */
  readonly isRegisteredElsewhere: boolean;
  /** The number of recovery codes it has left, or `null` when it is no set of recovery codes. */
  readonly remainingCodes: number | null;
};

/** A kind of second factor the page offers. */
export type ServerSecondFactorKind = {
  /** The name of the kind, which the form posts. */
  readonly kind: string;
  /** The text of its button, in the language of the page. */
  readonly displayName: string;
};

/** What the page that sets a second factor up shows and posts. */
export type ServerSecondFactorSetup = {
  /** The name of the kind, which the form posts. */
  readonly kind: string;
  /** The handle of the enrollment, which the form posts. */
  readonly flow: string;
  /** The name of the kind, in the language of the page. */
  readonly kindName: string;
  /** The setup key an authenticator app takes as text. */
  readonly setupKey: string;
  /** The `otpauth:` address an authenticator app reads from a QR code. */
  readonly setupUri: string;
  /** The number of characters the name the end-user gives it has at most. */
  readonly maxNameLength: number;
  /** The registration options of a passkey, as the JSON the browser's credential API needs, or `null` for a code. */
  readonly webauthnOptions: string | null;
};

/**
 * The state of a second-factor page the host rendered: the sign-in's code and chooser pages, and the security pages
 * beneath `security`. The host renders each of them in full, so the bundle calls no endpoint (ADR-1566).
 */
export type ServerSecondFactorPage = {
  /** The second factors the security page lists. */
  readonly factors: readonly ServerSecondFactor[];
  /** The kinds the page offers, to add on the security page and to choose on the others. */
  readonly kinds: readonly ServerSecondFactorKind[];
  /**
   * The number of characters the name of a second factor has at most, which the rename field limits, or `0` without
   * one.
   */
  readonly renameMaxNameLength: number;
  /** Whether the confirmation page asks for the password. */
  readonly asksForPassword: boolean;
  /** Whether the confirmation page asks for the code of a second factor. */
  readonly asksForCode: boolean;
  /** The page the confirmation page returns to, as its form posts it, or an empty text on every other page. */
  readonly returnUrl: string;
  /** Whether the host delivers the code of the sign-in, so the sign-in code page can send another. */
  readonly isDelivered: boolean;
  /** The address of the sign-in's chooser page, or `null` when the end-user has no other kind. */
  readonly otherKindsHref: string | null;
  /** The kind of the second factor the sign-in's code page asks for, or `null` on every other page. */
  readonly kind: string | null;
  /** The assertion options of the passkey the page asks for, as the JSON the browser needs, or `null` for a code. */
  readonly webauthnOptions: string | null;
  /** What sets a second factor up, or `null` on every other page. */
  readonly setup: ServerSecondFactorSetup | null;
  /** The recovery codes the page shows once, or an empty list on every other page. */
  readonly recoveryCodes: readonly string[];
  /** The name of the kind the page of recovery codes shows, or an empty text on every other page. */
  readonly recoveryCodesKindName: string;
  /** Whether the security page says that the account holds no recovery codes. */
  readonly isMissingRecoveryCodes: boolean;
};

/** The state of a page that is no second-factor page. */
export const EMPTY_SECOND_FACTOR_PAGE: ServerSecondFactorPage = {
  factors: [],
  kinds: [],
  renameMaxNameLength: 0,
  asksForPassword: false,
  asksForCode: false,
  returnUrl: '',
  isDelivered: false,
  otherKindsHref: null,
  kind: null,
  webauthnOptions: null,
  setup: null,
  recoveryCodes: [],
  recoveryCodesKindName: '',
  isMissingRecoveryCodes: false,
};

/** The text of the element the selector finds, or an empty text when it finds none. */
function textOf(container: Element, selector: string): string {
  return container.querySelector(selector)?.textContent ?? '';
}

/** The value of the hidden field of the given name, or an empty text when the page has none. */
function hiddenValueOf(container: Element, name: string): string {
  return (
    container.querySelector<HTMLInputElement>(`input[type="hidden"][name="${name}"]`)?.value ?? ''
  );
}

/** The instant of the `time` element with the given `data-moment`, or `null` when the item has none. */
function momentOf(item: Element, moment: string): string | null {
  return item.querySelector(`time[data-moment="${moment}"]`)?.getAttribute('datetime') ?? null;
}

/** The number in the item's `data-remaining-codes`, or `null` when the item has none. */
function remainingCodesOf(item: Element): number | null {
  const value = item.querySelector('[data-remaining-codes]')?.getAttribute('data-remaining-codes');
  return value == null ? null : Number(value);
}

/** Reads the state of a second-factor page the host rendered into the given container. */
export function readSecondFactorPage(container: HTMLElement): ServerSecondFactorPage {
  const factors = Array.from(container.querySelectorAll('li[data-credential-id]')).map((item) => ({
    // The selector matches the attribute, so it is never null.
    credentialId: item.getAttribute('data-credential-id')!,
    name: textOf(item, 'strong'),
    kindName: textOf(item, 'span'),
    addedWhen: momentOf(item, 'added'),
    lastUsedWhen: momentOf(item, 'last-used'),
    isSuspended: item.hasAttribute('data-suspended'),
    isRegisteredElsewhere: item.hasAttribute('data-registered-elsewhere'),
    remainingCodes: remainingCodesOf(item),
  }));
  const kinds = Array.from(
    container.querySelectorAll<HTMLButtonElement>(`button[name="${KIND_FIELD}"]`),
  ).map((button) => ({
    kind: button.value,
    // An element's textContent is never null.
    displayName: button.textContent!,
  }));
  const setupUri = container.querySelector('#setup-uri');
  const webauthnOptions = container.querySelector('#webauthn-options');
  const recoveryCodes = Array.from(container.querySelectorAll('#recovery-codes code')).map(
    // An element's textContent is never null.
    (code) => code.textContent!,
  );
  const factorName = container.querySelector<HTMLInputElement>('#factor-name');
  const renameField = container.querySelector<HTMLInputElement>('form.rename input[name="name"]');

  return {
    factors,
    kinds,
    renameMaxNameLength: renameField?.maxLength ?? 0,
    asksForPassword: container.querySelector('#confirm-password') !== null,
    asksForCode: container.querySelector('#confirm-code') !== null,
    returnUrl: hiddenValueOf(container, RETURN_URL_FIELD),
    isDelivered: container.querySelector('#resend') !== null,
    otherKindsHref: container.querySelector('#other-kinds')?.getAttribute('href') ?? null,
    kind:
      container
        .querySelector('[data-second-factor-kind]')
        ?.getAttribute('data-second-factor-kind') ?? null,
    webauthnOptions: webauthnOptions?.getAttribute('data-webauthn-options') ?? null,
    setup:
      (setupUri || webauthnOptions) && factorName
        ? {
            kind: hiddenValueOf(container, KIND_FIELD),
            flow: hiddenValueOf(container, FLOW_FIELD),
            kindName: textOf(container, 'h1'),
            setupKey: textOf(container, '#setup-key'),
            setupUri: setupUri?.textContent ?? '',
            maxNameLength: factorName.maxLength,
            webauthnOptions: webauthnOptions?.getAttribute('data-webauthn-options') ?? null,
          }
        : null,
    recoveryCodes,
    recoveryCodesKindName: recoveryCodes.length > 0 ? textOf(container, 'h1') : '',
    isMissingRecoveryCodes: container.querySelector('#recovery-codes-missing') !== null,
  };
}
