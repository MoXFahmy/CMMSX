import { describe, expect, it } from 'vitest';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import { ACTIONS, SOURCES, canFilterBySameChange, changeSummary, fileKind, parseChanges } from './activity';

const t = ((key: string, o?: Record<string, unknown>) => (key === 'activity.more' ? `+${o?.count} more` : key)) as never;

describe('activity log helpers (0.25.0)', () => {
  it('changeSummary lists the first three changes', () => {
    const s = changeSummary({
      Title: { from: 'Old', to: 'New' }, Priority: { from: 'Low', to: 'High' }, PasswordHash: { from: '••••', to: '••••' },
      Status: { from: 'Open', to: 'Closed' }, Notes: { to: 'x' },
    }, t);
    expect(s).toBe('Title: Old → New · Priority: Low → High · Password Hash: •••• → •••• · +2 more');
    expect(changeSummary(null, t)).toBe('');
    expect(changeSummary({ Summary: { to: 'Brand merged into Grundfos: 14 assets' } }, t)).toBe('Brand merged into Grundfos: 14 assets');
    expect(changeSummary({ Name: { from: null, to: 'Pump' } }, t)).toBe('Name: ∅ → Pump');
  });

  it('parseChanges reads the stored JSON and survives bad text', () => {
    expect(parseChanges('{"Title":{"from":"A","to":"B"}}')).toEqual({ Title: { from: 'A', to: 'B' } });
    expect(parseChanges('not json')).toBeNull();
    expect(parseChanges(null)).toBeNull();
  });

  it('fileKind groups like the server', () => {
    expect(fileKind('image/png', false)).toBe('Images');
    expect(fileKind('application/pdf', false)).toBe('Documents');
    expect(fileKind('image/png', true)).toBe('Signatures');
    expect(fileKind('video/mp4', false)).toBe('Videos');
    expect(fileKind('application/vnd.openxmlformats-officedocument.spreadsheetml.sheet', false)).toBe('Documents');
    expect(fileKind('application/zip', false)).toBe('Other');
  });

  it('every source has a label, API included (0.26.0)', () => {
    expect(SOURCES).toContain('API');
    for (const source of SOURCES) {
      expect((en.activity.sources as Record<string, string>)[source]).toBeTruthy();
      expect((ar.activity.sources as Record<string, string>)[source]).toBeTruthy();
    }
  });
});

describe('activity actions (0.29.4)', () => {
  it('every action the server writes has a label in both languages', () => {
    for (const a of ['PlanChanged', 'SubscriptionStateChanged', 'MissedOccurrencesSkipped', 'ExportRequested', 'ExportDownloaded', 'PasswordResetRequested', 'PasswordSet', 'PasswordReset']) {
      expect(ACTIONS).toContain(a);
      expect((en as { activity: { actions: Record<string, string> } }).activity.actions[a]).toBeTruthy();
      expect((ar as { activity: { actions: Record<string, string> } }).activity.actions[a]).toBeTruthy();
    }
  });
});

describe('4CSQL import in the activity log (0.29.7)', () => {
  it('labels the two actions in both languages', () => {
    for (const a of ['ImportedFrom4CSQL', 'WentLive']) {
      expect(ACTIONS).toContain(a);
      expect((en as { activity: { actions: Record<string, string> } }).activity.actions[a]).toBeTruthy();
      expect((ar as { activity: { actions: Record<string, string> } }).activity.actions[a]).toBeTruthy();
    }
    expect(en.activity.actions.ImportedFrom4CSQL).toBe('Imported from 4CSQL');
    expect(en.activity.actions.WentLive).toBe('Went live on CMX');
    expect(ar.activity.actions.ImportedFrom4CSQL).toBe('استيراد من 4CSQL');
    expect(ar.activity.actions.WentLive).toBe('بدء العمل على CMX');
  });

  it('does not offer the made-up "Imported from 4CSQL" row as a change to open', () => {
    const none = '00000000-0000-0000-0000-000000000000';
    expect(canFilterBySameChange(none)).toBe(false);
    expect(canFilterBySameChange(null)).toBe(false);
    expect(canFilterBySameChange(undefined)).toBe(false);
    expect(canFilterBySameChange('3f2c9a1e-8c1d-4a55-9f60-0d0c7e5a1b11')).toBe(true);
  });
});

describe('two-step sign-in and passkeys in the activity log (0.30.0)', () => {
  it('labels every two-step action the server writes, in both languages', () => {
    const actions = ['TwoStepEnabled', 'TwoStepDisabled', 'RecoveryCodesReplaced', 'RecoveryCodeUsed', 'TwoStepFailed',
      'PasskeyAdded', 'PasskeyRemoved', 'SignedInWithPasskey', 'SignInRefusedNetwork', 'NewDeviceSignIn'];
    for (const a of actions) {
      expect(ACTIONS).toContain(a);
      expect((en as { activity: { actions: Record<string, string> } }).activity.actions[a]).toBeTruthy();
      expect((ar as { activity: { actions: Record<string, string> } }).activity.actions[a]).toBeTruthy();
    }
    expect(en.activity.actions.SignedInWithPasskey).toBe('Signed in with a passkey');
    expect(ar.activity.actions.SignedInWithPasskey).toBe('تسجيل دخول بمفتاح مرور');
  });
});
