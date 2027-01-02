import { describe, expect, it } from 'vitest';
import { formatInstant } from './formatInstant.js';

describe('formatInstant', () => {
  it('returns the locale string of an ISO instant', () => {
    const value = '2026-05-01T12:30:00Z';
    expect(formatInstant(value)).toBe(new Date(value).toLocaleString());
  });

  it('returns an unparseable value as it is', () => {
    expect(formatInstant('not a date')).toBe('not a date');
  });
});
