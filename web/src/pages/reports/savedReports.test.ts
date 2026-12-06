import { describe, expect, it } from 'vitest';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import { PRESETS } from './presets';
import {
  arrangeColumns, choicesFromView, columnsToSave, moveColumn, paramsFromChoices, presetLabel, savedLink, shownColumns, type ReportChoices, type SavedReport,
} from './savedReports';

type Texts = { rep: { presets: Record<string, string> } };
const say = (l: Texts) => (key: string) => key.split('.').reduce<unknown>((o, k) => (o as Record<string, unknown>)?.[k], l) as string;

describe('columns to save', () => {
  it('keeps the picker\'s order and only the ticked columns', () => {
    expect(columnsToSave(['a', 'b', 'c', 'd'], ['d', 'a'])).toEqual(['a', 'd']);
  });

  it('keeps report order after moves', () => {
    const report = ['number', 'title', 'status', 'cost'];
    const moved = moveColumn(report, ['number', 'title', 'status', 'cost'], 'cost', -1); // cost above status
    expect(moved).toEqual(['number', 'title', 'cost', 'status']);
    expect(columnsToSave(moved, ['number', 'cost', 'status'])).toEqual(['number', 'cost', 'status']);
    expect(columnsToSave(moved, ['title', 'status'])).toEqual(['title', 'status']);
  });

  it('saves nothing (every column) when none is ticked or the report\'s own columns are all ticked in its own order', () => {
    expect(columnsToSave(['a', 'b'], [])).toBeNull();
    expect(columnsToSave(['a', 'b'], ['a', 'b'], ['a', 'b'])).toBeNull();
    expect(columnsToSave(['b', 'a'], ['a', 'b'], ['a', 'b'])).toEqual(['b', 'a']);
  });
});

describe('moving columns', () => {
  it('swaps with the next ticked column, never over an unticked one', () => {
    const order = ['a', 'b', 'c', 'd'];
    expect(moveColumn(order, ['a', 'c', 'd'], 'c', -1)).toEqual(['c', 'b', 'a', 'd']);
    expect(moveColumn(order, ['a', 'c', 'd'], 'a', 1)).toEqual(['c', 'b', 'a', 'd']);
    expect(moveColumn(order, ['a', 'c', 'd'], 'a', -1)).toEqual(order);
    expect(moveColumn(order, ['a', 'c', 'd'], 'd', 1)).toEqual(order);
  });
});

describe('arranging the picker', () => {
  it('lists the saved columns first, in their order, then the rest in report order', () => {
    expect(arrangeColumns(['a', 'b', 'c', 'd'], ['c', 'a'])).toEqual({ order: ['c', 'a', 'b', 'd'], picked: ['c', 'a'] });
  });

  it('ticks every column when nothing is saved, and drops saved columns the report no longer has', () => {
    expect(arrangeColumns(['a', 'b'], null)).toEqual({ order: ['a', 'b'], picked: ['a', 'b'] });
    expect(arrangeColumns(['a', 'b'], ['gone', 'b'])).toEqual({ order: ['b', 'a'], picked: ['b'] });
    expect(arrangeColumns(['a', 'b'], ['gone'])).toEqual({ order: ['a', 'b'], picked: ['a', 'b'] });
  });
});

describe('shown columns', () => {
  const cols = [{ key: 'a', label: 'A' }, { key: 'b', label: 'B' }, { key: 'c', label: 'C' }];
  it('filters and orders a result\'s columns like the server does', () => {
    expect(shownColumns(cols, ['c', 'nope', 'a', 'c']).map((c) => c.key)).toEqual(['c', 'a']);
  });
  it('shows every column when none is chosen, or none of the chosen exists', () => {
    expect(shownColumns(cols, null)).toBe(cols);
    expect(shownColumns(cols, [])).toBe(cols);
    expect(shownColumns(cols, ['nope'])).toBe(cols);
  });
});

describe('period presets', () => {
  it('are the server\'s keys', () => {
    expect(PRESETS.map((p) => p.key).sort()).toEqual(['last12', 'last30', 'last7', 'last90', 'lastMonth', 'lastYear', 'thisMonth', 'ytd']);
  });

  it('have a label in both languages, for every key and for custom dates', () => {
    for (const l of [en, ar] as Texts[]) {
      const t = say(l);
      for (const key of [...PRESETS.map((p) => p.key), null, '']) {
        const label = presetLabel(key, t);
        expect(label).toBeTruthy();
        expect(label).not.toContain('rep.presets');
      }
      expect(new Set(PRESETS.map((p) => presetLabel(p.key, t))).size).toBe(PRESETS.length);
      expect(presetLabel(null, t)).toBe(t('rep.presets.custom'));
    }
  });

  it('last 7 and last 30 days end today, as on the server', () => {
    expect(PRESETS.find((p) => p.key === 'last7')!.range('2026-12-04')).toEqual(['2026-11-28', '2026-12-04']);
    expect(PRESETS.find((p) => p.key === 'last30')!.range('2026-12-04')).toEqual(['2026-11-05', '2026-12-04']);
  });
});

describe('choices of the report view', () => {
  const view = { hasRange: true, preset: 'last90', from: '2026-09-06', to: '2026-12-04', siteId: 's1', groupBy: 'month', days: '180', assetId: '', year: '', components: '', costCentreId: '', assetGroupId: '', categoryId: '' };

  it('save a preset instead of its dates', () => {
    expect(choicesFromView(view)).toEqual<ReportChoices>({ preset: 'last90', from: null, to: null, siteId: 's1', groupBy: 'month', days: 180, assetId: null, year: null, components: null, costCentreId: null, assetGroupId: null, categoryId: null, tradeId: null, showEnded: null });
  });

  it('save the dates when the period is custom, and no period for a report without one', () => {
    expect(choicesFromView({ ...view, preset: '' })).toMatchObject({ preset: null, from: '2026-09-06', to: '2026-12-04' });
    expect(choicesFromView({ ...view, hasRange: false })).toMatchObject({ preset: null, from: null, to: null });
  });

  it('keep a chosen year, asset and components switch', () => {
    expect(choicesFromView({ ...view, year: '2025', assetId: 'a1', components: 'true' })).toMatchObject({ year: 2025, assetId: 'a1', components: true });
  });

  it('keep a chosen category and put it back in the address (0.39.0)', () => {
    const choices = choicesFromView({ ...view, categoryId: 'c1' });
    expect(choices.categoryId).toBe('c1');
    expect(paramsFromChoices(choices).categoryId).toBe('c1');
    expect(paramsFromChoices(choicesFromView(view)).categoryId).toBeUndefined();
  });

  it('fill the view again through its address', () => {
    const choices = choicesFromView({ ...view, year: '2025', components: 'true' });
    const params = paramsFromChoices(choices);
    expect(params).toEqual({ preset: 'last90', siteId: 's1', groupBy: 'month', days: '180', year: '2025', components: 'true' });
    const dated = paramsFromChoices(choicesFromView({ ...view, preset: '' }));
    expect(dated).toMatchObject({ from: '2026-09-06', to: '2026-12-04' });
    expect(dated.preset).toBeUndefined();
  });
});

describe('opening a saved report', () => {
  const saved: SavedReport = {
    id: 'r1', name: 'Costs', reportKey: 'maintenance-costs', reportTitle: 'Maintenance costs', choices: { preset: 'ytd', siteId: 's1' }, columns: ['asset', 'cost'],
    ownerUserId: 'u1', ownerName: 'Ann', sharedRoleIds: [], mine: true, canEdit: true, createdAt: '2026-12-04T00:00:00Z', updatedAt: null,
  };

  it('links to the report with its choices and columns', () => {
    const [path, query] = savedLink(saved).split('?');
    expect(path).toBe('/reports/maintenance-costs');
    const q = new URLSearchParams(query);
    expect(q.get('preset')).toBe('ytd');
    expect(q.get('siteId')).toBe('s1');
    expect(q.get('cols')).toBe('asset,cost');
  });

  it('keeps the category in the link (0.39.0)', () => {
    const q = new URLSearchParams(savedLink({ ...saved, reportKey: 'fmea', choices: { preset: 'ytd', categoryId: 'c1' } }).split('?')[1]);
    expect(q.get('categoryId')).toBe('c1');
  });

  it('has no columns in the link when it shows them all', () => {
    expect(new URLSearchParams(savedLink({ ...saved, columns: null }).split('?')[1]).has('cols')).toBe(false);
  });
});
