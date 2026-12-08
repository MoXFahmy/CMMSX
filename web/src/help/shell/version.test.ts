import { describe, expect, it } from 'vitest';
import { newer } from './version';

/** D29: release numbers compare part by part as numbers, so 0.100.0 is newer than 0.43.0. */
describe('newer', () => {
  it('compares each part as a number, not as text', () => {
    expect(newer('0.100.0', '0.43.0')).toBe(true);
    expect(newer('0.43.0', '0.100.0')).toBe(false);
    expect(newer('0.43.0', '0.9.1')).toBe(true);
    expect(newer('1.0.0', '0.99.99')).toBe(true);
    expect(newer('0.43.1', '0.43.0')).toBe(true);
  });

  it('is false for the same version', () => {
    expect(newer('0.43.0', '0.43.0')).toBe(false);
  });

  it('treats an empty or missing value as older than any release', () => {
    expect(newer('0.43.0', '')).toBe(true);
    expect(newer('', '0.43.0')).toBe(false);
    expect(newer('', '')).toBe(false);
  });
});
