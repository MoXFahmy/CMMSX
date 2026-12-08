import { describe, expect, it } from 'vitest';
import { settingsTabRedirect } from './settingsTab';

describe('the settings landing tab (Help 2, 0.44.0)', () => {
  const shown = ['organization', 'users'];

  it('sends /settings, with no tab or an empty one, to the organization tab', () => {
    expect(settingsTabRedirect(undefined, shown)).toBe('/settings/organization');
    expect(settingsTabRedirect('', shown)).toBe('/settings/organization');
  });

  it('leaves a tab the person can see alone', () => {
    expect(settingsTabRedirect('users', shown)).toBeNull();
    expect(settingsTabRedirect('organization', shown)).toBeNull();
  });

  it('sends a tab that does not exist, or one the person cannot see, to the organization tab', () => {
    expect(settingsTabRedirect('bogus', shown)).toBe('/settings/organization');
    expect(settingsTabRedirect('users', ['organization'])).toBe('/settings/organization');
    expect(settingsTabRedirect('security/old-page', ['organization', 'security'])).toBe('/settings/organization');
  });
});
