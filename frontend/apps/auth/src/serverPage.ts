import {
  EMPTY_SECOND_FACTOR_PAGE,
  readSecondFactorPage,
  type ServerSecondFactorPage,
} from './secondFactorPage.js';

/** The non-redirectable authorization error the host rendered at the protocol endpoint. */
export type ServerAuthorizationError = {
  /** The error code, from the element's `data-error-code` attribute or else its text. */
  readonly code: string;
  /** The human-readable description the host showed, or `null` when it gave none. */
  readonly description: string | null;
};

/** A connection the page the host rendered offers. */
export type ServerConnection = {
  /** The connection's name, which the form posts. */
  readonly name: string;
  /** The text the picker shows. */
  readonly displayName: string;
};

/** A redirect connection the login page offers. */
export type ServerRedirectConnection = {
  /** The connection's name, from the id of its button. */
  readonly name: string;
  /** The text the button shows. */
  readonly displayName: string;
  /** The address its form posts to, which begins the sign-in through the connection. */
  readonly action: string;
};

/**
 * The state of the page the host rendered. The page the host rendered is the bundle's initial state, so mounting
 * discards no input: what the end-user typed or the browser autofilled, the field that had focus, the consent scopes
 * the end-user cleared, and the authorization error the host reported (ADR-1253).
 */
export type ServerPage = {
  /** The non-empty values of the text, email and password inputs, by input id. */
  readonly fieldValues: Readonly<Record<string, string>>;
  /** The values of the consent `scope` checkboxes the end-user cleared. */
  readonly clearedScopes: readonly string[];
  /** The id of the input that had focus, or `null` when none inside the page had. */
  readonly focusedFieldId: string | null;
  /** The authorization error the page reports, or `null` when it reports none. */
  readonly authorizationError: ServerAuthorizationError | null;
  /** The address of the login page's forgot-password link, or `null` when the page has none. */
  readonly forgotPasswordHref: string | null;
  /** The connections the form offers: every option of the picker, or the one the hidden field carries. */
  readonly connections: readonly ServerConnection[];
  /** The name of the connection the form preselects, or `null` when it selects none. */
  readonly selectedConnection: string | null;
  /** The redirect connections the login page offers, each with the address its form posts to. */
  readonly redirectConnections: readonly ServerRedirectConnection[];
  /** The state of a second-factor page, which is empty on every other page. */
  readonly secondFactor: ServerSecondFactorPage;
};

/** The state of a page that has no input and reports no error. */
export const EMPTY_SERVER_PAGE: ServerPage = {
  fieldValues: {},
  clearedScopes: [],
  focusedFieldId: null,
  authorizationError: null,
  forgotPasswordHref: null,
  connections: [],
  selectedConnection: null,
  redirectConnections: [],
  secondFactor: EMPTY_SECOND_FACTOR_PAGE,
};

const CARRIED_INPUT_TYPES: ReadonlySet<string> = new Set(['text', 'email', 'password']);

/**
 * Reads the state of the page the host rendered into the given container, before the bundle replaces it. The active
 * element is passed in so the caller decides which document's focus is read.
 */
export function readServerPage(container: HTMLElement, activeElement: Element | null): ServerPage {
  const fieldValues: Record<string, string> = {};
  for (const input of container.querySelectorAll<HTMLInputElement>('input[id]')) {
    if (CARRIED_INPUT_TYPES.has(input.type) && input.value !== '') {
      fieldValues[input.id] = input.value;
    }
  }

  const clearedScopes = Array.from(
    container.querySelectorAll<HTMLInputElement>('input[type="checkbox"][name="scope"]'),
  )
    .filter((checkbox) => !checkbox.checked)
    .map((checkbox) => checkbox.value);

  const focusedFieldId =
    activeElement instanceof HTMLInputElement &&
    activeElement.id !== '' &&
    container.contains(activeElement)
      ? activeElement.id
      : null;

  const errorElement = container.querySelector('#authorization-error');
  const authorizationError: ServerAuthorizationError | null = errorElement
    ? {
        // An element's textContent is never null.
        code: errorElement.getAttribute('data-error-code') ?? errorElement.textContent!,
        description:
          container.querySelector('#authorization-error-description')?.textContent ?? null,
      }
    : null;

  const forgotPasswordHref =
    container.querySelector('#forgot-password-link')?.getAttribute('href') ?? null;

  const picker = container.querySelector<HTMLSelectElement>('select#connection');
  const hidden = container.querySelector<HTMLInputElement>(
    'input[type="hidden"][name="connection"]',
  );
  let connections: ServerConnection[] = [];
  let selectedConnection: string | null = null;
  if (picker) {
    // The blank option the host writes when it preselects none asks for a choice; it is not a connection.
    connections = Array.from(picker.options)
      .filter((option) => option.value !== '')
      .map((option) => ({
        name: option.value,
        displayName: option.textContent ?? option.value,
      }));
    // The picker's live value, so a choice made before the bundle loaded is kept.
    selectedConnection = picker.value === '' ? null : picker.value;
  } else if (hidden) {
    connections = [{ name: hidden.value, displayName: hidden.value }];
    selectedConnection = hidden.value;
  }

  const redirectConnections: ServerRedirectConnection[] = [];
  for (const button of container.querySelectorAll<HTMLButtonElement>('button[id^="connection-"]')) {
    const action = button.closest('form')?.getAttribute('action');
    if (action) {
      redirectConnections.push({
        name: button.id.slice('connection-'.length),
        // An element's textContent is never null.
        displayName: button.textContent!,
        action,
      });
    }
  }

  return {
    fieldValues,
    clearedScopes,
    focusedFieldId,
    authorizationError,
    forgotPasswordHref,
    connections,
    selectedConnection,
    redirectConnections,
    secondFactor: readSecondFactorPage(container),
  };
}

/**
 * Writes a value carried from the page the host rendered into an input, only when the input is empty. It writes the DOM
 * `value` property, never the `value` attribute that React's `defaultValue` writes, so a carried password stays out of
 * the markup.
 */
export function writeCarriedValue(input: HTMLInputElement | null, value: string | undefined): void {
  if (input !== null && value !== undefined && input.value === '') {
    input.value = value;
  }
}
