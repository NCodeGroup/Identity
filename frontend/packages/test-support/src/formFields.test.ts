import { describe, expect, it } from 'vitest';
import { fieldsOf, type FieldRoot, type FormField } from './formFields.js';

// This workspace's tests run without a DOM, so the root is the one method the reader calls.
function createRoot(inputs: readonly FormField[]): FieldRoot {
  return { querySelectorAll: () => inputs };
}

describe('fieldsOf', () => {
  it('reads the name and the value of each input', () => {
    const root = createRoot([
      { name: 'code', value: '' },
      { name: 'ui_locales', value: 'en' },
    ]);

    expect(fieldsOf(root)).toEqual({ code: '', ui_locales: 'en' });
  });

  it('reads no field of a root without an input', () => {
    expect(fieldsOf(createRoot([]))).toEqual({});
  });
});
