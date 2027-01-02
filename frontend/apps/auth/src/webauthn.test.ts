import { describe, expect, it, vi } from 'vitest';
import {
  assertionToJson,
  base64UrlToBytes,
  bytesToBase64Url,
  registrationToJson,
  submitPasskeyResponse,
  toCreationOptions,
  toRequestOptions,
} from './webauthn.js';

function buffer(...values: number[]): ArrayBuffer {
  return new Uint8Array(values).buffer;
}

function fakeCredential(response: object): PublicKeyCredential {
  return {
    id: 'AQID',
    rawId: buffer(1, 2, 3),
    type: 'public-key',
    response,
    authenticatorAttachment: null,
    getClientExtensionResults: () => ({}),
  } as unknown as PublicKeyCredential;
}

describe('webauthn', () => {
  it('round-trips base64url without padding', () => {
    const bytes = new Uint8Array([0xfb, 0xff, 0xfe, 0x01, 0x02]);
    const text = bytesToBase64Url(bytes);
    expect(text).toBe('-__-AQI');
    expect(text).not.toContain('=');
    expect(Array.from(base64UrlToBytes(text))).toEqual(Array.from(bytes));
    expect(Array.from(base64UrlToBytes(bytesToBase64Url(buffer(9, 8))))).toEqual([9, 8]);
  });

  it("decodes the creation options' challenge, user id and excluded ids", () => {
    const options = toCreationOptions(
      JSON.stringify({
        rp: { id: 'example.com', name: 'Example' },
        user: { id: 'AQID', name: 'a', displayName: 'A' },
        challenge: 'BAUG',
        pubKeyCredParams: [{ type: 'public-key', alg: -7 }],
        excludeCredentials: [{ type: 'public-key', id: 'BwgJ' }],
      }),
    );
    expect(Array.from(options.challenge as Uint8Array)).toEqual([4, 5, 6]);
    expect(Array.from(options.user.id as Uint8Array)).toEqual([1, 2, 3]);
    expect(Array.from(options.excludeCredentials![0]!.id as Uint8Array)).toEqual([7, 8, 9]);
    expect(options.rp.id).toBe('example.com');
  });

  it("decodes the request options' allowed ids", () => {
    const options = toRequestOptions(
      JSON.stringify({
        rpId: 'example.com',
        challenge: 'BAUG',
        allowCredentials: [{ type: 'public-key', id: 'AQID' }],
      }),
    );
    expect(Array.from(options.challenge as Uint8Array)).toEqual([4, 5, 6]);
    expect(Array.from(options.allowCredentials![0]!.id as Uint8Array)).toEqual([1, 2, 3]);
    expect(options.rpId).toBe('example.com');
  });

  it("writes a registration's response as JSON", () => {
    const json = JSON.parse(
      registrationToJson(
        fakeCredential({
          clientDataJSON: buffer(1),
          attestationObject: buffer(2, 3),
          getTransports: () => ['internal'],
        }),
      ),
    );
    expect(json).toEqual({
      id: 'AQID',
      rawId: 'AQID',
      type: 'public-key',
      response: { clientDataJSON: 'AQ', attestationObject: 'AgM', transports: ['internal'] },
      clientExtensionResults: {},
    });
  });

  it("writes a registration's response with its authenticator attachment", () => {
    const credential = {
      ...fakeCredential({ clientDataJSON: buffer(1), attestationObject: buffer(2) }),
      authenticatorAttachment: 'platform',
    } as unknown as PublicKeyCredential;
    const json = JSON.parse(registrationToJson(credential));
    expect(json.authenticatorAttachment).toBe('platform');
  });

  it("writes an assertion's response with its user handle and authenticator attachment", () => {
    const credential = {
      ...fakeCredential({
        clientDataJSON: buffer(1),
        authenticatorData: buffer(2),
        signature: buffer(3),
        userHandle: buffer(4),
      }),
      authenticatorAttachment: 'platform',
    } as unknown as PublicKeyCredential;
    const json = JSON.parse(assertionToJson(credential));
    expect(json.authenticatorAttachment).toBe('platform');
    expect(json.response.userHandle).toBe('BA');
  });

  it("writes an assertion's response without an empty user handle", () => {
    const json = JSON.parse(
      assertionToJson(
        fakeCredential({
          clientDataJSON: buffer(1),
          authenticatorData: buffer(2),
          signature: buffer(3),
          userHandle: buffer(),
        }),
      ),
    );
    expect('userHandle' in json.response).toBe(false);
  });

  it("writes an assertion's response without a user handle", () => {
    const json = JSON.parse(
      assertionToJson(
        fakeCredential({
          clientDataJSON: buffer(1),
          authenticatorData: buffer(2),
          signature: buffer(3),
          userHandle: null,
        }),
      ),
    );
    expect(json.response).toEqual({
      clientDataJSON: 'AQ',
      authenticatorData: 'Ag',
      signature: 'Aw',
    });
    expect('userHandle' in json.response).toBe(false);
  });

  describe('submitPasskeyResponse', () => {
    const credential = fakeCredential({});

    it('writes the credential into the field and submits the form', async () => {
      const code = document.createElement('input');
      const form = document.createElement('form');
      form.submit = vi.fn();

      const result = await submitPasskeyResponse(
        () => Promise.resolve(credential),
        () => 'json',
        code,
        form,
      );

      expect(result).toBe(true);
      expect(code.value).toBe('json');
      expect(form.submit).toHaveBeenCalledOnce();
    });

    it('returns true without a form to submit', async () => {
      const code = document.createElement('input');

      const result = await submitPasskeyResponse(
        () => Promise.resolve(credential),
        () => 'json',
        code,
        null,
      );

      expect(result).toBe(true);
      expect(code.value).toBe('json');
    });

    it('returns false when the browser refuses', async () => {
      const form = document.createElement('form');
      form.submit = vi.fn();

      const result = await submitPasskeyResponse(
        () => Promise.reject(new Error('refused')),
        () => 'json',
        document.createElement('input'),
        form,
      );

      expect(result).toBe(false);
      expect(form.submit).not.toHaveBeenCalled();
    });

    it('returns false when the browser answers no credential', async () => {
      const result = await submitPasskeyResponse(
        () => Promise.resolve(null),
        () => 'json',
        document.createElement('input'),
        null,
      );

      expect(result).toBe(false);
    });

    it('returns false when the field is missing', async () => {
      const result = await submitPasskeyResponse(
        () => Promise.resolve(credential),
        () => 'json',
        null,
        null,
      );

      expect(result).toBe(false);
    });
  });
});
