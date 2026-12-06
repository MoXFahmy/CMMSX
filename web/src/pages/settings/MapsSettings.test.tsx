import { afterEach, describe, expect, it, vi } from 'vitest';
import '@/i18n';
import ar from '@/locales/ar.json';
import { renderHtml, renderSeeded, withoutStyles } from '@/test/render';
import { MapsSettings, MapsSettingsView, mapsBody, radiusProblem, reconcileDraft } from './MapsSettings';
import { readFileSync } from 'node:fs';
import { organizationBody, takeSaved } from './organizationBody';

/** 0.42.0 (§9): Settings › Organization › Maps. */
const auth = vi.hoisted(() => ({ me: null as unknown }));
vi.mock('@/auth/AuthContext', async (orig) => ({
  ...(await orig<typeof import('@/auth/AuthContext')>()),
  useAuth: () => ({ can: () => true, me: auth.me, refresh: async () => {} }),
}));

const server = { styleUrl: 'https://tiles.example/style' };
const doc = { name: 'Org', slug: 'org', settings: { currency: 'EGP', emailEnabled: true, maps: { on: true, checkIn: false, checkInRadiusM: 200 } } };
const draft = { on: true, checkIn: true, checkInRadiusM: 200 as number | '' };
const view = (over: Partial<Parameters<typeof MapsSettingsView>[0]> = {}) => withoutStyles(renderHtml(
  <MapsSettingsView draft={draft} editable busy={false} onChange={() => {}} onSave={() => {}} {...over} />));

describe('the Maps settings card', () => {
  afterEach(() => { auth.me = null; });

  it('is hidden when the server has no map style', () => {
    auth.me = { maps: null, tenant: { settings: {} } };
    expect(withoutStyles(renderSeeded(<MapsSettings />, [[['settings'], doc]]))).toBe('');
  });

  it('shows the switch, check-in and its distance, each with its help text, when the server has a style', () => {
    auth.me = { maps: server, tenant: { settings: {} } };
    const html = withoutStyles(renderSeeded(<MapsSettings />, [[['settings'], doc]]));
    expect(html).toContain('Show maps');
    expect(html).toContain('Shows the map, positions on assets and locations, and linear assets. Switched off, none of it shows.');
    expect(html).toContain('Check-in at jobs');
    expect(html).toContain('Records only the distance from the job when a technician presses Check in. CMX never tracks people.');
    expect(html).toContain('Check-in distance (m)');
  });

  it('says the distance must be 50 to 2,000 m, and accepts the ends', () => {
    expect(view({ draft: { ...draft, checkInRadiusM: 49 } })).toContain('Check-in distance must be between 50 and 2,000 m.');
    expect(view({ draft: { ...draft, checkInRadiusM: 2001 } })).toContain('Check-in distance must be between 50 and 2,000 m.');
    expect(view({ draft: { ...draft, checkInRadiusM: '' } })).toContain('Check-in distance must be between 50 and 2,000 m.');
    expect(view()).not.toContain('Check-in distance must be between');
    expect(radiusProblem(50)).toBeNull();
    expect(radiusProblem(2000)).toBeNull();
    expect(radiusProblem(49.5)).not.toBeNull();
  });

  it('is read-only without settings.manage', () => {
    const html = view({ editable: false });
    expect((html.match(/<input[^>]*>/g) ?? []).filter((i) => !/disabled/.test(i))).toEqual([]);
    expect(html).not.toContain('>Save<');
    expect(view()).toContain('>Save<');
  });

  it('saves the whole settings block it just read with only maps replaced', () => {
    const fresh = { name: 'Org', settings: { currency: 'EGP', emailEnabled: true, disabledEmails: ['x'], maps: { on: false, checkIn: false, checkInRadiusM: 200 } } };
    expect(mapsBody(fresh, { on: true, checkIn: true, checkInRadiusM: 300 })).toEqual({
      name: 'Org', settings: { currency: 'EGP', emailEnabled: true, disabledEmails: ['x'], maps: { on: true, checkIn: true, checkInRadiusM: 300 } },
    });
  });

  it("has its words in Arabic as the word table has them", () => {
    expect(ar.mapsSettings.show).toBe('إظهار الخرائط');
    expect(ar.mapsSettings.showHint).toBe('يُظهر الخريطة ومواقع الأصول والأماكن والأصول الخطية. عند الإيقاف لا يظهر شيء من ذلك.');
    expect(ar.mapsSettings.checkIn).toBe('تسجيل الحضور في الأعمال');
    expect(ar.mapsSettings.checkInHint).toBe('يسجّل فقط المسافة عن العمل حين يضغط الفني تسجيل الحضور. لا يتتبّع CMX الأشخاص أبداً.');
    expect(ar.mapsSettings.radius).toBe('مسافة تسجيل الحضور (م)');
    expect(ar.mapsSettings.radiusRange).toBe('يجب أن تكون مسافة تسجيل الحضور بين 50 و2,000 م.');
  });
});

describe('the Organization form keeps the Maps card (F7)', () => {
  it('saves what it loaded plus the e-mail keys and maps as they are now', () => {
    const loaded = { name: 'Org', settings: { currency: 'EGP', emailEnabled: false, disabledEmails: [], emailRecipients: {}, maps: { on: false, checkIn: false, checkInRadiusM: 200 } } };
    const now = { settings: { emailEnabled: true, disabledEmails: ['a'], emailRecipients: { x: ['y'] }, maps: { on: true, checkIn: true, checkInRadiusM: 300 } } };
    const body = organizationBody(loaded, now);
    expect(body.settings).toMatchObject({ currency: 'EGP', emailEnabled: true, disabledEmails: ['a'], emailRecipients: { x: ['y'] }, maps: { on: true, checkIn: true, checkInRadiusM: 300 } });
    expect(body.name).toBe('Org');
  });
});

// Final review F7: saving the Maps card (it refreshes the settings) used to put the Organization form back to what was saved, wiping edits.
describe('saving another card keeps unsaved Organization edits', () => {
  type Org = { name: string; settings: { currency?: string; maps?: { on: boolean; checkInEnabled: boolean; checkInRadiusM: number } } };
  /** Mantine's form as far as the sync goes: values, and the clean copy dirtiness is judged against. */
  const fakeForm = (start: Org) => {
    let values = start; let clean = start;
    return {
      get values() { return values; },
      type: (v: Org) => { values = v; },
      isDirty: () => JSON.stringify(values) !== JSON.stringify(clean),
      setValues: (v: Org) => { values = v; },
      resetDirty: (v?: Org) => { clean = v ?? values; },
    };
  };
  const off = { on: false, checkInEnabled: false, checkInRadiusM: 200 };
  const on = { ...off, on: true };

  it('keeps the edited name when the Maps card saves, and takes the fresh copy after its own save', () => {
    const form = fakeForm({ name: '', settings: {} });
    takeSaved(form, { name: 'Acme', settings: { currency: 'EGP', maps: off } });
    expect(form.values.name).toBe('Acme');
    form.type({ ...form.values, name: 'Acme Ltd' });

    takeSaved(form, { name: 'Acme', settings: { currency: 'EGP', maps: on } }); // the Maps card saved and the settings came back
    expect(form.values).toEqual({ name: 'Acme Ltd', settings: { currency: 'EGP', maps: off } });

    form.resetDirty(form.values); // the Organization form's own save
    takeSaved(form, { name: 'Acme Ltd', settings: { currency: 'EGP', maps: on } });
    expect(form.values).toEqual({ name: 'Acme Ltd', settings: { currency: 'EGP', maps: on } });
    expect(form.isDirty()).toBe(false);
  });

  it('is how the Organization form syncs, marking itself clean on its own save before the settings refresh', () => {
    const page = readFileSync(new URL('./SettingsPage.tsx', import.meta.url), 'utf8');
    expect(page).toContain('takeSaved(form, data && { name: data.name, settings: data.settings })');
    const save = page.slice(page.indexOf("await put('/settings', organizationBody(v, now));"));
    expect(save.indexOf('form.resetDirty(v)')).toBeGreaterThan(0);
    expect(save.indexOf('form.resetDirty(v)')).toBeLessThan(save.indexOf("invalidateQueries({ queryKey: ['settings'] })"));
  });
});

describe('the Maps draft against fresh data', () => {
  const stored = { on: false, checkIn: false, checkInRadiusM: 200 as number | '' };
  const refreshed = { on: true, checkIn: false, checkInRadiusM: 200 as number | '' };
  it('follows the stored values while untouched', () => {
    expect(reconcileDraft(stored, stored, refreshed)).toEqual(refreshed);
  });
  it('keeps what was typed when the settings reload under it', () => {
    const typed = { ...stored, checkInRadiusM: 350 };
    expect(reconcileDraft(typed, stored, refreshed)).toEqual(typed);
  });
});
