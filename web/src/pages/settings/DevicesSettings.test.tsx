import { describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import ar from '@/locales/ar.json';
import { renderHtml, withoutStyles } from '@/test/render';
import type { DeviceRow } from '@/api/types';
import { DevicesView, SignOutConfirmBody } from './DevicesSettings';

const now = Date.parse('2026-12-06T12:00:00Z');
const ago = (hours: number) => new Date(now - hours * 3_600_000).toISOString();
const row = (over: Partial<DeviceRow> = {}): DeviceRow => ({
  id: 'd1', userId: 'u1', personName: 'Karim Fathy', email: 'karim@example.test', deviceName: 'Android app 0.42.0', appVersion: '0.42.0', viewVersion: '0.42.0',
  createdAt: ago(500), lastSeenAt: ago(2), lastSyncAt: ago(3), pendingActions: 0, push: true, country: 'EG', ...over,
});
/** The markup as text: the server renderer writes an apostrophe as &#x27;. */
const text = (html: string) => withoutStyles(html).replace(/&#x27;/g, "'");
const view = (rows: DeviceRow[], oneSession?: boolean) => text(renderHtml(
  <DevicesView rows={rows} now={now} zone="Africa/Cairo" oneSession={oneSession} onSignOut={() => {}} onEverywhere={() => {}} />));
const chip = (html: string, id: string) => html.match(new RegExp(`<[^>]*data-testid="${id}"[^>]*>`))?.[0] ?? '';

describe('Phones and devices (0.42.0)', () => {
  it('lists the columns', () => {
    const html = view([row()]);
    for (const h of ['Person', 'Device', 'App version', 'View version', 'Signed in', 'Last used', 'Last sync', 'Waiting to send', 'Notifications', 'Country']) expect(html).toContain(h);
    expect(html).toContain('Karim Fathy');
    expect(html).toContain('Android app 0.42.0');
  });

  it("says a row on an app before 0.42.0 can't use GPS", () => {
    expect(view([row({ appVersion: '0.41.0' })])).toContain("Can't use GPS (update the app)");
    expect(view([row({ appVersion: '0.42.0' })])).not.toContain("Can't use GPS");
    expect(view([row({ appVersion: null, viewVersion: null })])).not.toContain("Can't use GPS");
  });

  it('shows what is waiting to send in amber', () => {
    const html = view([row({ pendingActions: 3 })]);
    expect(html).toContain('Waiting to send: 3');
    expect(chip(html, 'waiting-chip')).toContain('data-level="amber"');
    expect(view([row({ pendingActions: 0 })])).not.toContain('Waiting to send: 0');
  });

  it('shows how long since the last sync: plain, amber, red, and never', () => {
    expect(view([row({ lastSyncAt: ago(5) })])).not.toContain('Not synced for');
    const amber = view([row({ lastSyncAt: ago(2 * 24 + 1) })]);
    expect(amber).toContain('Not synced for 2 days');
    expect(chip(amber, 'sync-chip')).toContain('data-level="amber"');
    const red = view([row({ lastSyncAt: ago(6 * 24) })]);
    expect(red).toContain('Not synced for 6 days');
    expect(chip(red, 'sync-chip')).toContain('data-level="red"');
    const never = view([row({ lastSyncAt: null })]);
    expect(never).toContain('Never');
    expect(never).not.toContain('Not synced for');
    expect(chip(never, 'sync-chip')).toContain('data-level="red"');
  });

  it('shows the full time in the organization zone on hover of a relative time', () => {
    expect(view([row({ lastSeenAt: '2026-12-06T07:12:00Z' })])).toContain('title="06/12/2026, 09:12');
  });

  it("shows the one-device rule's state with a link to its setting", () => {
    const on = view([], true);
    expect(on).toContain('One session per person is on.');
    expect(on).toContain('href="/settings/security"');
    expect(view([], false)).toContain('One session per person is off.');
    expect(view([], undefined)).not.toContain('One session per person');
  });

  it('has Sign out on a row and Sign out everywhere for the person', () => {
    const html = view([row()]);
    expect(html).toContain('>Sign out<');
    expect(html).toContain('Sign out everywhere');
  });

  it('says no devices when there are none', () => {
    expect(view([])).toContain('No devices.');
  });

  it('confirms a sign-out with the exact text', () => {
    expect(text(renderHtml(<SignOutConfirmBody />))).toContain("The phone will sign out at its next connection. Changes it hasn't sent stay on it until this person signs in again.");
  });

  it('has its words in Arabic as the word table has them', () => {
    expect(ar.phones.title).toBe('الهواتف والأجهزة');
    expect(ar.phones.appVersion).toBe('إصدار التطبيق');
    expect(ar.phones.viewVersion).toBe('إصدار الواجهة');
    expect(ar.phones.lastSync).toBe('آخر مزامنة');
    expect(ar.phones.waiting).toBe('في انتظار الإرسال');
    expect(ar.phones.waitingChip).toBe('في انتظار الإرسال: {{n}}');
    expect(ar.phones.notSyncedDays_few).toBe('لم تتم المزامنة منذ {{n}} أيام');
    expect(ar.phones.noGps).toBe('لا يمكن استخدام GPS (حدّث التطبيق)');
    expect(ar.phones.signOutConfirm).toBe('سيُسجَّل خروج الهاتف عند اتصاله التالي. التغييرات التي لم يرسلها تبقى عليه حتى يسجّل هذا الشخص الدخول مجدداً.');
  });
});

describe('day counts read right in both languages', () => {
  const en = i18n.getFixedT('en');
  const arT = i18n.getFixedT('ar');
  it('uses the singular for 1 and the plural from 2', () => {
    expect(en('phones.notSyncedDays', { count: 1, n: 1 })).toBe('Not synced for 1 day');
    expect(en('phones.notSyncedDays', { count: 2, n: 2 })).toBe('Not synced for 2 days');
    expect(en('phones.notSyncedDays', { count: 5, n: 5 })).toBe('Not synced for 5 days');
    expect(en('phones.notSynced', { count: 1, n: 1 })).toBe('Not synced for more than 1 day');
    expect(arT('phones.notSyncedDays', { count: 1, n: 1 })).toBe('لم تتم المزامنة منذ يوم');
    expect(arT('phones.notSyncedDays', { count: 2, n: 2 })).toBe('لم تتم المزامنة منذ يومين');
    expect(arT('phones.notSyncedDays', { count: 5, n: 5 })).toBe('لم تتم المزامنة منذ 5 أيام');
    expect(arT('phones.notSynced', { count: 1, n: 1 })).toBe('لم تتم المزامنة منذ أكثر من يوم');
    expect(arT('phones.notSyncedDays', { count: 14, n: 14 })).toBe('لم تتم المزامنة منذ 14 يوماً');
    expect(arT('phones.notSyncedDays', { count: 30, n: 30 })).toBe('لم تتم المزامنة منذ 30 يوماً');
    expect(arT('phones.notSyncedDays', { count: 100, n: 100 })).toBe('لم تتم المزامنة منذ 100 يوم');
    expect(arT('phones.notSynced', { count: 14, n: 14 })).toBe('لم تتم المزامنة منذ أكثر من 14 يوماً');
    expect(arT('phones.notSynced', { count: 30, n: 30 })).toBe('لم تتم المزامنة منذ أكثر من 30 يوماً');
    expect(arT('phones.notSynced', { count: 5, n: 5 })).toBe('لم تتم المزامنة منذ أكثر من 5 أيام');
  });
  it('says Last used, as the per-person screen does', () => {
    expect(en('phones.lastSeen')).toBe('Last used');
    expect(arT('phones.lastSeen')).toBe('آخر استخدام');
  });
});
