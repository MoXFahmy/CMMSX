import { describe, expect, it } from 'vitest';
import { countryName } from './countryName';

describe('countryName', () => {
  it('names a country in the reader\'s language', () => {
    expect(countryName('EG', 'en')).toBe('Egypt');
    expect(countryName('EG', 'ar')).toBe('مصر');
    expect(countryName('us', 'en')).toBe('United States');
  });

  it('says nothing when there is no country, and falls back to the code for one it cannot name', () => {
    expect(countryName(null, 'en')).toBeNull();
    expect(countryName('', 'en')).toBeNull();
    // A well-formed code no country has: whatever this ICU calls it ("Unknown Region", or the code), never nothing and never a throw.
    const unknown = countryName('ZZ', 'en');
    expect(typeof unknown).toBe('string');
    expect(unknown).not.toBe('');
    expect(countryName('not a code', 'en')).toBe('not a code');
  });
});
