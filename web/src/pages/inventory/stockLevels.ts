import dayjs from 'dayjs';
import { fmtPrice, fmtQty } from '@/components/utils';

/** Stock-level recommendations (0.38.0): the shapes the server sends and the pure helpers the screen uses. */
export type StockKind = 'Regular' | 'Sporadic' | 'CriticalInsurance' | 'New' | 'NotEnoughHistory' | 'SlowMoving' | 'Obsolete' | 'NoUse';
export const STOCK_KINDS: StockKind[] = ['Regular', 'Sporadic', 'CriticalInsurance', 'New', 'NotEnoughHistory', 'SlowMoving', 'Obsolete', 'NoUse'];
export type LeadTimeSource = 'Actual' | 'Catalogue' | 'Part' | 'Default';
export type StockClass = 'Low' | 'Medium' | 'High' | 'Critical';
export const STOCK_CLASSES: StockClass[] = ['Critical', 'High', 'Medium', 'Low'];
export type StockSort = 'excess' | 'stockouts' | 'part';
export const STOCK_SORTS: StockSort[] = ['excess', 'stockouts', 'part'];

/** A level's four numbers. */
export type StockFour = { min: number; reorder: number; max: number; reorderQuantity: number };

export type StockRow = {
  id: string; stockLevelId: string; partId: string; partNumber: string; partName: string; storeId: string; storeName: string; siteId: string; siteName: string;
  kind: StockKind; class: StockClass; serviceLevel: number; monthlyUse: number; leadTimeDays: number; leadTimeSource: LeadTimeSource; leadTimeSamples: number;
  current: StockFour; recommended: StockFour | null; valueBefore: number; valueAfter: number; stockoutsBefore: number | null; stockoutsAfter: number | null;
  excessValue: number; onHand: number; lastUseOn: string | null; isCriticalSpare: boolean; isCovered: boolean;
};

export type StockTotals = {
  valueBefore: number; valueAfter: number; stockoutsBefore: number; stockoutsAfter: number; excess: number; toChange: number; byKind: Record<string, number>;
};

/** Lines on one page of the recommendations and of the slow list: the most the server sends at once. */
export const LIST_PAGE_SIZE = 100;

export type StockList = { total: number; totals: StockTotals; rows: StockRow[] };
export type WhyLine = { key: string; values: Record<string, string> };
export type MonthUse = { month: string; use: number };
export type StockDetail = StockRow & { months: MonthUse[]; leadSamples: number[]; why: WhyLine[] };
export type StockExplanation = { text: string; cached: boolean };

/** One line of the slow list (§5): `id` is the stored recommendation (what a proposal names); `usedIn` are the other stores where the part had use. */
export type SlowUsedIn = { storeId: string; storeName: string; siteName: string };
export type SlowRow = {
  id: string; stockLevelId: string; partId: string; partNumber: string; partName: string; storeId: string; storeName: string; siteId: string; siteName: string; kind: StockKind;
  onHand: number; value: number; lastUseOn: string | null; usedIn: SlowUsedIn[];
};

/** One page of the slow list: the count and value at risk of every line, and this page's lines. */
export type SlowList = { total: number; value: number; rows: SlowRow[] };

/** One critical spare on one covered site: `classRule` is "flag" (marked critical) or "asset" (used on a protected asset, named in `protectedAssets`, up to 5 of `protectedAssetCount`). */
export type CriticalSpareStatus = 'Ok' | 'BelowMinimum' | 'NoneHeld';
export type CriticalSpare = {
  partId: string; partNumber: string; partName: string; siteId: string; siteName: string; stores: { storeId: string; storeName: string; onHand: number }[]; onHand: number;
  requiredMinimum: number; status: CriticalSpareStatus; classRule: string; protectedAssets: string[]; protectedAssetCount: number; leadTimeDays: number; leadTimeSource: LeadTimeSource;
};

/** What the list is asked for: the server's `StockFilter` fields. */
export type StockFilter = {
  siteId: string | null; storeId: string | null; class: StockClass | null; kind: StockKind | null; criticalSpare: boolean | null;
  search: string | null; changesOnly: boolean; sort: StockSort;
};

type T = (key: string, options?: Record<string, unknown>) => string;

/** The filter held in an address's values (`site`, `store`, `class`, `kind`, `spare`, `search`, `changes`, `sort`). Anything unknown is ignored. */
export function filterOf(params: URLSearchParams): StockFilter {
  const kind = params.get('kind') as StockKind | null;
  const cls = params.get('class') as StockClass | null;
  const sort = params.get('sort') as StockSort | null;
  return {
    siteId: params.get('site') || null, storeId: params.get('store') || null,
    class: cls && STOCK_CLASSES.includes(cls) ? cls : null, kind: kind && STOCK_KINDS.includes(kind) ? kind : null,
    criticalSpare: params.get('spare') === '1' ? true : null, search: params.get('search')?.trim() || null,
    changesOnly: params.get('changes') === '1', sort: sort && STOCK_SORTS.includes(sort) ? sort : 'excess',
  };
}

/** The filter as the list's query: only what is set. (`class` is the server's query name.) */
export function filterQuery(f: StockFilter): Record<string, string | boolean | undefined> {
  return {
    siteId: f.siteId ?? undefined, storeId: f.storeId ?? undefined, class: f.class ?? undefined, kind: f.kind ?? undefined,
    criticalSpare: f.criticalSpare ?? undefined, search: f.search ?? undefined, changesOnly: f.changesOnly || undefined, sort: f.sort,
  };
}

/** How many filters are set (the sort is not one). */
export const activeFilters = (f: StockFilter): number =>
  [f.siteId, f.storeId, f.class, f.kind, f.criticalSpare, f.search].filter((x) => x !== null).length + (f.changesOnly ? 1 : 0);

export const kindLabel = (kind: string, t: T): string => t(`stock.kind.${kind}`);

const zero = (f: StockFour) => f.min === 0 && f.reorder === 0 && f.max === 0 && f.reorderQuantity === 0;

/**
 * What the recommendation does to the level: 'stop' when it is to stop re-ordering (all four 0 while the level has numbers), 'up' or 'down' by the
 * maximum (then the re-order level, minimum and quantity when that is equal), 'same' when nothing differs or there are no numbers.
 */
export function changeLabel(current: StockFour, recommended: StockFour | null): 'up' | 'down' | 'same' | 'stop' {
  if (!recommended) return 'same';
  if (zero(recommended)) return zero(current) ? 'same' : 'stop';
  for (const k of ['max', 'reorder', 'min', 'reorderQuantity'] as const) {
    if (recommended[k] > current[k]) return 'up';
    if (recommended[k] < current[k]) return 'down';
  }
  return 'same';
}

/** The four summary cards: value now → recommended, stock-outs a year now → recommended, the excess value, and how many levels would change. */
export function cardFigures(totals: StockTotals) {
  return {
    value: { now: totals.valueBefore, after: totals.valueAfter },
    stockouts: { now: totals.stockoutsBefore, after: totals.stockoutsAfter },
    excess: totals.excess,
    toChange: totals.toChange,
  };
}

/** The monthly use as bars, oldest first. No bars at all when every month is 0 (a chart of nothing says nothing). */
export function monthBars(months: MonthUse[]): { month: string; label: string; use: number }[] {
  if (months.every((m) => m.use === 0)) return [];
  return [...months].sort((a, b) => a.month.localeCompare(b.month)).map((m) => ({ month: m.month, label: dayjs(`${m.month}-01`).format('MMM YY'), use: m.use }));
}

const NUMERIC = ['days', 'samples', 'n', 'perMonth', 'months', 'monthsWithUse', 'percent', 'holdingRate', 'size', 'packs'];

/** The words after "class": why the part has it, with the assets (up to the five the server names) and how many more. */
function ruleText(values: Record<string, string>, t: T): string {
  const parts = [t(`stock.rule.${values.rule || 'unlinked'}`)];
  if (values.assets) parts.push(t('stock.rule.assets', { assets: values.assets }));
  const more = Number(values.more);
  if (more > 0) parts.push(t('stock.rule.more', { count: more }));
  return parts.join(' ');
}

/** One "why" line in words: its `stock.why.<key>` text, filled with the server's values (numbers formatted, money in the organization's currency, names translated). */
export function whyLine(why: WhyLine, t: T, currency = 'USD'): string {
  const v: Record<string, unknown> = { ...why.values };
  for (const k of NUMERIC) if (why.values[k] !== undefined) v[k] = fmtQty(Number(why.values[k]));
  if (why.values.orderingCost !== undefined) v.orderingCost = fmtPrice(Number(why.values.orderingCost), currency);
  if (why.values.class) v.class = t(`criticality.${why.values.class}`);
  if (why.values.source) v.source = t(`stock.leadSource.${why.values.source}`);
  if (why.values.kind) v.kind = kindLabel(why.values.kind, t);
  if (why.key === 'serviceLevel') v.rule = ruleText(why.values, t);
  return t(`stock.why.${why.key}`, v);
}

export const whyLines = (why: WhyLine[], t: T, currency = 'USD'): string[] => why.map((w) => whyLine(w, t, currency));

/** Stock-outs to one place (the server's own rounding), for showing. */
export const oneDecimal = (v: number | null | undefined): string => (v === null || v === undefined ? '—' : fmtQty(Math.round(v * 10) / 10));
