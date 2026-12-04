import { describe, expect, it } from 'vitest';
import '@/i18n';
import { renderHtml, withoutStyles } from '@/test/render';
import { HealthSettingsView, type HealthDraft } from './HealthSettingsPage';
import { DEFAULT_WEIGHTS, defaultMatrix } from './healthSettings';

const draft: HealthDraft = { weights: [...DEFAULT_WEIGHTS], matrix: defaultMatrix(), mrrFlagPercent: 30 };
const view = (over: Partial<Parameters<typeof HealthSettingsView>[0]> = {}) => withoutStyles(renderHtml(
  <HealthSettingsView draft={draft} errors={{}} busy={null} outcome={null} onChange={() => {}} onSave={() => {}} onRecalculate={() => {}} {...over} />));

describe('Settings > Asset health', () => {
  it('shows a weight for each of the eight contributors, with what it measures', () => {
    const html = view();
    for (const name of ['Age', 'Preventive maintenance', 'Breakdowns', 'Readings', 'Backlog', 'Downtime', 'Maintenance cost', 'Checklist steps']) expect(html).toContain(name);
    expect(html).toContain('Age against the expected life.');
    expect(html).toContain('Checklist steps answered not OK.');
  });
  it('shows the 25 cells of the matrix, Reset to default, the threshold and the two actions', () => {
    const html = view();
    expect((html.match(/Level for consequence \d and likelihood \d/g) ?? []).length).toBe(25);
    expect(html).toContain('Reset to default');
    expect(html).toContain('Flag when maintenance reaches');
    expect(html).toContain('Recalculate now');
    expect(html).toContain('>Save<');
  });
  it('says the save stands when another recalculation held the lock', () => {
    expect(view({ outcome: { kind: 'saved', result: { relevelled: 3, recalculated: null } } })).toContain('the next run catches up');
  });
  it('reports what a save changed and recalculated', () => {
    const html = view({ outcome: { kind: 'saved', result: { relevelled: 3, recalculated: { assets: 40, scored: 38, seconds: 1.2 } } } });
    expect(html).toContain('3 assessed assets changed level.');
    expect(html).toContain('38 of 40 assets have a score.');
  });
  it('shows a weights error from the server', () => {
    expect(view({ errors: { weights: 'Give at least one contributor a weight above 0.' } })).toContain('Give at least one contributor a weight above 0.');
  });
});
