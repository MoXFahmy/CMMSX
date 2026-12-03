import { describe, expect, it } from 'vitest';
import '@/i18n';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import type { CodeCheckRun } from '@/api/types';
import { renderHtml, withoutStyles } from '@/test/render';
import { CodeCheckRunView, canFlag, runIsActive } from './CodeCheckSettings';
import { RequiredCodesGroup, effectiveRequiredCodes, withRequiredCodes } from './RequiredCodes';

const run = (over: Partial<CodeCheckRun> = {}): CodeCheckRun => ({
  id: 'r1', mode: 'Count', status: 'Done', requestedByName: 'Sam Admin', requestedAt: '2026-12-01T10:00:00Z', total: 42,
  counts: { Missing: 30, CatchAll: 20 }, ...over,
});
const view = (r: CodeCheckRun | null, over: { enabled?: boolean; savedEnabled?: boolean } = {}) =>
  withoutStyles(renderHtml(<CodeCheckRunView run={r} enabled={over.enabled ?? true} savedEnabled={over.savedEnabled ?? true} busy={false} onRun={() => {}} />));
/** The opening tag of the button whose text is `label`. */
const button = (html: string, label: string) => html.match(new RegExp(`<button[^>]*>(?:(?!</button>)[\\s\\S])*${label}`))?.[0] ?? '';

describe('required codes (0.31.0)', () => {
  it('required codes save as one object', () => {
    // Nothing chosen yet: the group starts from the older "cause on breakdown work" switch.
    const old = { requireFailureCodeForBreakdowns: true, requiredCodes: null };
    expect(effectiveRequiredCodes(old)).toEqual({ symptom: false, cause: true, remedy: false, workTypes: ['Breakdown'], whenAssetWasDown: false });
    expect(effectiveRequiredCodes({ requireFailureCodeForBreakdowns: false, requiredCodes: undefined }))
      .toEqual({ symptom: false, cause: false, remedy: false, workTypes: [], whenAssetWasDown: false });
    // One tick changes one thing, and the whole object is what gets saved.
    expect(withRequiredCodes(old, { remedy: true })).toEqual({ symptom: false, cause: true, remedy: true, workTypes: ['Breakdown'], whenAssetWasDown: false });
    expect(withRequiredCodes(old, { workTypes: ['Breakdown', 'Corrective'], whenAssetWasDown: true }))
      .toEqual({ symptom: false, cause: true, remedy: false, workTypes: ['Breakdown', 'Corrective'], whenAssetWasDown: true });
    // Once saved, the object is what counts, not the older switch.
    const saved = { requireFailureCodeForBreakdowns: true, requiredCodes: { symptom: true, cause: false, remedy: false, workTypes: [], whenAssetWasDown: true } };
    expect(effectiveRequiredCodes(saved).cause).toBe(false);
  });

  it('shows the group with its words', () => {
    const html = withoutStyles(renderHtml(<RequiredCodesGroup value={effectiveRequiredCodes({ requireFailureCodeForBreakdowns: true })} editable onChange={() => {}} />));
    for (const w of ['Required codes', 'Symptom', 'Cause', 'Remedy', 'For these kinds of work', 'Also when the asset was down']) expect(html).toContain(w);
    expect(html).toContain('Breakdown');
  });
});

describe('the past check (0.31.0)', () => {
  it('count first, then flag', () => {
    // "Flag these jobs" only after a count that is done.
    expect(view(null)).not.toContain('Flag these jobs');
    expect(view(run({ status: 'Queued' }))).not.toContain('Flag these jobs');
    expect(view(run({ status: 'Running' }))).not.toContain('Flag these jobs');
    expect(view(run({ status: 'Failed', error: 'Stopped' }))).not.toContain('Flag these jobs');
    const counted = view(run());
    expect(counted).toContain('42 jobs would be flagged');
    expect(counted).toContain('A breakdown without a cause, or a symptom without a remedy');
    expect(counted).toContain('A catch-all code was used');
    expect(counted).not.toContain('Codes without notes'); // that reason was dropped in the 3 Dec tuning
    expect(counted).toContain('Flag these jobs');
    expect(counted).toContain('Sam Admin');
    // After the flagging itself: its result, and a new count, not another flagging.
    const applied = view(run({ mode: 'Apply', total: 42 }));
    expect(applied).toContain('42 jobs flagged');
    expect(applied).not.toContain('Flag these jobs');
    expect(applied).toContain('Check the last 12 months');
    expect(canFlag(run())).toBe(true);
    expect(canFlag(run({ mode: 'Apply' }))).toBe(false);
    expect(canFlag(null)).toBe(false);
  });

  it('refreshes only while a run is waiting or running', () => {
    expect(runIsActive(run({ status: 'Queued' }))).toBe(true);
    expect(runIsActive(run({ status: 'Running' }))).toBe(true);
    expect(runIsActive(run())).toBe(false);
    expect(runIsActive(run({ status: 'Failed' }))).toBe(false);
    expect(runIsActive(null)).toBe(false);
  });

  it('a failed run says so and offers a new count', () => {
    const html = view(run({ status: 'Failed', error: 'Stopped' }));
    expect(html).toContain('Failed');
    expect(html).toContain('Check the last 12 months');
    expect(button(html, 'Check the last 12 months')).not.toContain('disabled');
  });

  it('buttons off when the check is off', () => {
    const counted = run();
    const on = view(counted);
    expect(button(on, 'Flag these jobs')).toContain('<button'); // found, so the checks below mean something
    expect(button(on, 'Check the last 12 months')).not.toContain('disabled');
    expect(button(on, 'Flag these jobs')).not.toContain('disabled');
    // Off in the form, or off as saved (what the server goes by).
    for (const off of [{ enabled: false }, { savedEnabled: false, enabled: true }]) {
      const html = view(counted, off);
      expect(button(html, 'Check the last 12 months')).toContain('disabled');
      expect(button(html, 'Flag these jobs')).toContain('disabled');
    }
    expect(view(counted, { savedEnabled: false, enabled: true })).toContain('Save the settings first');
    expect(view(counted)).not.toContain('Save the settings first');
    // And while a run is waiting or running.
    expect(button(view(run({ status: 'Running' })), 'Check the last 12 months')).toContain('disabled');
    expect(button(view(run({ status: 'Queued' })), 'Check the last 12 months')).toContain('disabled');
  });

  it('has its words in both languages', () => {
    expect(en.codeCheck.settings.flagThese).toBe('Flag these jobs');
    expect(ar.codeCheck.settings.flagThese).toBeTruthy();
    expect(ar.settings.required.title).toBeTruthy();
  });
});
