/**
 * UI-free helpers over the browser's WebAuthn API: converting the server's JSON forms of the options
 * (`PublicKeyCredentialCreationOptionsJSON`, `PublicKeyCredentialRequestOptionsJSON`) into the binary forms
 * `navigator.credentials` takes, and the credential it returns into the JSON forms the server reads
 * (`RegistrationResponseJSON`, `AuthenticationResponseJSON`). Every byte value is base64url without padding.
 */

/** Decodes base64url text, with or without padding, into bytes. */
export function base64UrlToBytes(value: string): Uint8Array {
  const base64 = value.replace(/-/g, '+').replace(/_/g, '/');
  const padded = base64 + '='.repeat((4 - (base64.length % 4)) % 4);
  const binary = atob(padded);
  const bytes = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) {
    bytes[i] = binary.charCodeAt(i);
  }
  return bytes;
}

/** Encodes bytes as base64url text without padding. */
export function bytesToBase64Url(bytes: ArrayBuffer | Uint8Array): string {
  const view = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes);
  let binary = '';
  for (const byte of view) {
    binary += String.fromCharCode(byte);
  }
  return btoa(binary).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
}

interface DescriptorJson {
  readonly id: string;
  readonly type: PublicKeyCredentialType;
  readonly transports?: AuthenticatorTransport[];
}

function toDescriptors(
  descriptors: readonly DescriptorJson[] | undefined,
): PublicKeyCredentialDescriptor[] | undefined {
  return descriptors?.map((descriptor) => ({
    ...descriptor,
    id: base64UrlToBytes(descriptor.id) as BufferSource,
  }));
}

/** Reads the server's registration options JSON into the options `navigator.credentials.create` takes. */
export function toCreationOptions(json: string): PublicKeyCredentialCreationOptions {
  const options = JSON.parse(json) as Omit<
    PublicKeyCredentialCreationOptions,
    'challenge' | 'user' | 'excludeCredentials'
  > & {
    challenge: string;
    user: Omit<PublicKeyCredentialUserEntity, 'id'> & { id: string };
    excludeCredentials?: DescriptorJson[];
  };
  const { excludeCredentials, ...rest } = options;
  const result: PublicKeyCredentialCreationOptions = {
    ...rest,
    challenge: base64UrlToBytes(options.challenge) as BufferSource,
    user: { ...options.user, id: base64UrlToBytes(options.user.id) as BufferSource },
  };
  const excluded = toDescriptors(excludeCredentials);
  if (excluded) {
    result.excludeCredentials = excluded;
  }
  return result;
}

/** Reads the server's sign-in options JSON into the options `navigator.credentials.get` takes. */
export function toRequestOptions(json: string): PublicKeyCredentialRequestOptions {
  const options = JSON.parse(json) as Omit<
    PublicKeyCredentialRequestOptions,
    'challenge' | 'allowCredentials'
  > & {
    challenge: string;
    allowCredentials?: DescriptorJson[];
  };
  const { allowCredentials, ...rest } = options;
  const result: PublicKeyCredentialRequestOptions = {
    ...rest,
    challenge: base64UrlToBytes(options.challenge) as BufferSource,
  };
  const allowed = toDescriptors(allowCredentials);
  if (allowed) {
    result.allowCredentials = allowed;
  }
  return result;
}

/** Writes a registration's credential as the `RegistrationResponseJSON` the server reads. */
export function registrationToJson(credential: PublicKeyCredential): string {
  const response = credential.response as AuthenticatorAttestationResponse;
  const id = bytesToBase64Url(credential.rawId);
  const json: Record<string, unknown> = {
    id,
    rawId: id,
    type: credential.type,
    response: {
      clientDataJSON: bytesToBase64Url(response.clientDataJSON),
      attestationObject: bytesToBase64Url(response.attestationObject),
      transports: typeof response.getTransports === 'function' ? response.getTransports() : [],
    },
    clientExtensionResults: credential.getClientExtensionResults(),
  };
  if (credential.authenticatorAttachment) {
    json.authenticatorAttachment = credential.authenticatorAttachment;
  }
  return JSON.stringify(json);
}

/** Writes a sign-in's credential as the `AuthenticationResponseJSON` the server reads. */
export function assertionToJson(credential: PublicKeyCredential): string {
  const response = credential.response as AuthenticatorAssertionResponse;
  const id = bytesToBase64Url(credential.rawId);
  const body: Record<string, unknown> = {
    clientDataJSON: bytesToBase64Url(response.clientDataJSON),
    authenticatorData: bytesToBase64Url(response.authenticatorData),
    signature: bytesToBase64Url(response.signature),
  };
  if (response.userHandle && response.userHandle.byteLength > 0) {
    body.userHandle = bytesToBase64Url(response.userHandle);
  }
  const json: Record<string, unknown> = {
    id,
    rawId: id,
    type: credential.type,
    response: body,
    clientExtensionResults: credential.getClientExtensionResults(),
  };
  if (credential.authenticatorAttachment) {
    json.authenticatorAttachment = credential.authenticatorAttachment;
  }
  return JSON.stringify(json);
}

/** Whether the browser can create and use a passkey. */
export function isWebAuthnAvailable(): boolean {
  return (
    typeof PublicKeyCredential !== 'undefined' &&
    typeof navigator.credentials?.create === 'function'
  );
}

/**
 * Runs a passkey ceremony, writes the JSON of its credential into the hidden field and submits the form. Returns `true`
 * once the form is submitted, or `false` when the browser refuses, answers no credential or the field is missing.
 */
export async function submitPasskeyResponse(
  ceremony: () => Promise<Credential | null>,
  toJson: (credential: PublicKeyCredential) => string,
  code: HTMLInputElement | null,
  form: HTMLFormElement | null,
): Promise<boolean> {
  try {
    const credential = await ceremony();
    if (!credential || !code) {
      return false;
    }
    code.value = toJson(credential as PublicKeyCredential);
    form?.submit();
    return true;
  } catch {
    return false;
  }
}
