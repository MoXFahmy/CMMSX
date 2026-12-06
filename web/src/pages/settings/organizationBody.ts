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

/** The part of a Mantine form the Organization form's sync uses. */
type Syncable<T> = { isDirty: () => boolean; setValues: (v: T) => void; resetDirty: (v?: T) => void };

/**
 * Final review F7: the Organization form takes the saved settings when they change (its own save, another card's save such as Maps, the logo)
 * only while nothing in it is being edited, so saving another card never wipes what someone is typing here. Its own save marks it clean first
 * (`resetDirty` with what it sent), so the fresh copy still arrives after it.
 */
export function takeSaved<T extends { name: string; settings: Partial<TenantSettings> }>(form: Syncable<T>, data: T | undefined): void {
  if (!data || form.isDirty()) return;
  form.setValues(data);
  form.resetDirty();
}
