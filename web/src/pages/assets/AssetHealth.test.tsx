import { describe, expect, it } from 'vitest';
import { renderHtml } from '@/test/render';
import { HealthView } from './AssetHealth';
import type { AssetHealthDetail, AssetLinks } from '@/api/types';

const row = (key: string, score: number | null, weight: number, pointsLost: number, facts: Record<string, unknown> | null = {}) => ({ key, score, weight, pointsLost, facts });

const detail = (over: Partial<AssetHealthDetail> = {}): AssetHealthDetail => ({
  asOf: '2026-12-03', health: 62, band: 'fair', likelihood: 2, consequence: 4, consequenceSource: 'assessment', risk: 8, riskBand: 'medium',
  contributors: [
    // Deliberately not in order: the tab must sort them by points lost.
    row('cost', 70, 1, 0.9, { ratio: 1.1 }), row('pm', 80, 2, 1.2, { counted: 8, onTime: 6, overdue: 1 }), row('readings', null, 2, 0, { points: 0, alarms: 0, alerts: 0 }),
    row('age', 55, 3, 4.1, { effectiveAge: 6.4, expectedLife: 10 }), row('backlog', 90, 1, 0.5, { open: 1, old: 0 }), row('steps', 100, 1, 0, { ok: 3, notOk: 0 }),
    row('breakdowns', 30, 3, 6.5, { n: 4, last: 3, prev: 1 }), row('downtime', 100, 2, 0, { planned: 100, down: 0 }),
  ],
  assessment: { safety: 3, production: 4, cost: null, environment: null, likelihood: 2, assessed: true, criticality: 'High' },
  effectiveAge: 6.4, expectedLife: 10, endOfLife: '2030-06-01', mrr: 12.5, mrrSource: 'replacement', mrrFlag: false,
  // One point is no line: the chart itself is left to the build check (it warns about a Mantine prop when rendered without a DOM).
  trend: [{ day: '2026-12-03', health: 62, risk: 8 }], ...over,
});

const links: AssetLinks = { feeds: [], drives: [], fedBy: [], drivenBy: [], backsUp: [], backedUpBy: [], stops: [] };
const withLinks = (over: Partial<AssetLinks>, health: AssetHealthDetail | { asOf: null } = detail()) =>
  renderHtml(<HealthView assetId="a1" health={health} links={{ ...links, ...over }} canEdit scored criticality="High" assessed ratings={{ safety: null, production: null, cost: null, environment: null, likelihood: null }}
    replacementCost={null} ageAdjustYears={null} />);
const view = (health: AssetHealthDetail | { asOf: null }, canEdit = true) =>
  renderHtml(<HealthView assetId="a1" health={health} links={links} canEdit={canEdit} scored criticality="High" assessed ratings={{ safety: 3, production: 4, cost: null, environment: null, likelihood: 2 }}
    replacementCost={null} ageAdjustYears={null} />);

describe('asset health tab', () => {
  it('shows the score, band, as-of date and risk', () => {
    const html = view(detail());
    expect(html).toContain('62');
    expect(html).toContain('Fair');
    expect(html).toContain('03 Dec 2026');
    expect(html).toContain('Medium');
  });
  it('orders the contributors by points lost, largest first', () => {
    const html = view(detail());
    const at = (text: string) => html.indexOf(text);
    expect(at('4 breakdowns in 12 months, rising')).toBeGreaterThan(-1);
    expect(at('4 breakdowns in 12 months, rising')).toBeLessThan(at('6.4 years old, expected life 10 years'));
    expect(at('6.4 years old, expected life 10 years')).toBeLessThan(at('6 of 8 on time, 1 overdue'));
    expect(at('6 of 8 on time, 1 overdue')).toBeLessThan(at('Cost is 110% of the year before'));
  });
  it('says not enough data for a contributor with no score, and no history for a short trend', () => {
    expect(view(detail())).toContain('Not enough data');
    expect(view(detail())).toContain('No history yet.');
  });
  it('says not calculated yet, and offers Calculate now only to editors', () => {
    const editor = view({ asOf: null });
    expect(editor).toContain('Not calculated yet');
    expect(editor).toContain('Calculate now');
    const viewer = view({ asOf: null }, false);
    expect(viewer).toContain('Not calculated yet');
    expect(viewer).not.toContain('Calculate now');
  });
  it('hides the edit controls without edit permission', () => {
    expect(view(detail(), true)).toContain('Save assessment');
    expect(view(detail(), false)).not.toContain('Save assessment');
    expect(view(detail(), false)).not.toContain('Add link');
  });
  it('says the purchase price was used only when the ratio fell back to it', () => {
    expect(view(detail())).toContain('Maintenance cost is 12.5% of the replacement cost');
    expect(view(detail())).not.toContain('Purchase price used');
    expect(view(detail({ mrrSource: 'purchase' }))).toContain('Purchase price used: the asset has no replacement cost');
    expect(view(detail({ mrr: null, mrrSource: null }))).not.toContain('Purchase price used');
  });
  it('copes with no money facts, and shows them when the server sends them', () => {
    expect(view(detail())).not.toContain('Maintenance cost:');
    expect(view(detail({ money: { c1: 1200, c0: 1000, replacementCost: 5000 } }))).toContain('Maintenance cost:');
  });
  it('says a live backup stops nothing only when something could stop', () => {
    const backup = { linkId: 'l1', assetId: 'b1', assetNumber: 'B-1', name: 'Spare pump', consequence: 3, status: 'Active' as const, note: null };
    expect(withLinks({ backedUpBy: [backup] })).not.toContain('so nothing stops');
    expect(withLinks({ backedUpBy: [backup], feeds: [{ ...backup, linkId: 'l2' }] })).toContain('so nothing stops');
    expect(withLinks({})).toContain('Nothing else stops.');
  });
  it('links a missing install date to its data-quality queue (R20), and an input with no queue to nothing', () => {
    const rows = [row('age', null, 3, 0, { effectiveAge: null, expectedLife: 10 }), row('pm', null, 2, 0, { counted: 0, onTime: 0, overdue: 0 })];
    const html = view(detail({ contributors: rows }));
    expect(html).toContain('/assets/health?tab=quality&amp;queue=no-install-date');
    expect(html).not.toContain('queue=no-expected-life');
    expect((html.match(/tab=quality/g) ?? []).length).toBe(1);
  });
});
