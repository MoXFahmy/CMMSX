import type { TenantSettings } from '@/api/types';

/**
 * What the Organization form saves: what it loaded, plus the keys other cards own (e-mail on the Notifications tab, Maps in its own card) as they are
 * now, so saving the organization never undoes them.
 */
export function organizationBody<T extends { settings: Partial<TenantSettings> }>(loaded: T, now: { settings: Partial<TenantSettings> }): T {
  return {
    ...loaded,
    settings: {
      ...loaded.settings,
      emailEnabled: now.settings.emailEnabled,
      disabledEmails: now.settings.disabledEmails,
      emailRecipients: now.settings.emailRecipients,
      maps: now.settings.maps,
    },
  };
}
