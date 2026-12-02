// The failure-code suggestion rule. A port of the server's CodeSuggest.Rank: both must give the same answers
// (shared cases: server/FourC.Cmms.Tests/Data/code-suggest-cases.json).

export type CodeKind = 'Symptom' | 'Cause' | 'Remedy';
export type CodeTier = 'Asset' | 'Model' | 'Category' | 'Organization';
export type Confidence = 'Low' | 'Medium' | 'High';

/** One group of past jobs that share the same symptom, cause and remedy. */
export type HistoryRow = { symptomId: string | null; causeId: string | null; remedyId: string | null; count: number; lastUsed: string };
export type CodeHistoryTiers = { asset: HistoryRow[]; model: HistoryRow[]; category: HistoryRow[]; organization: HistoryRow[] };
/** How often the code was used (count) out of all jobs that count (of) in the tier it came from. */
export type CodeSuggestion = { codeId: string; confidence: Confidence; tier: CodeTier; count: number; of: number };

const MAX_SUGGESTIONS = 3, MIN_JOBS = 3, HIGH_SHARE = 60, MEDIUM_SHARE = 30, HIGH_COUNT = 3;

const codeOf = (r: HistoryRow, kind: CodeKind): string | null =>
  kind === 'Symptom' ? r.symptomId : kind === 'Cause' ? r.causeId : r.remedyId;

const total = (rows: HistoryRow[]) => rows.reduce((n, r) => n + r.count, 0);

/** The first of asset, model, category with enough jobs; otherwise the organization, however thin. */
function choose(h: CodeHistoryTiers, kind: CodeKind, symptomId: string | null, causeId: string | null): { tier: CodeTier; rows: HistoryRow[] } {
  const counting = (rows: HistoryRow[]) => rows
    .filter((r) => codeOf(r, kind) !== null)
    .filter((r) => kind !== 'Cause' || symptomId === null || r.symptomId === symptomId)
    .filter((r) => kind !== 'Remedy' || causeId === null || r.causeId === causeId);

  const tiers: [CodeTier, HistoryRow[]][] = [['Asset', h.asset], ['Model', h.model], ['Category', h.category]];
  for (const [tier, source] of tiers) {
    const rows = counting(source);
    if (total(rows) >= MIN_JOBS) return { tier, rows };
  }
  return { tier: 'Organization', rows: counting(h.organization) };
}

function confidenceOf(count: number, of: number, tier: CodeTier): Confidence {
  if (count * 100 >= HIGH_SHARE * of && count >= HIGH_COUNT && (tier === 'Asset' || tier === 'Model')) return 'High';
  return count * 100 >= MEDIUM_SHARE * of ? 'Medium' : 'Low';
}

export function rankCodes(
  h: CodeHistoryTiers, kind: CodeKind, symptomId: string | null, causeId: string | null,
  inactive: ReadonlySet<string>, max: number = MAX_SUGGESTIONS,
): CodeSuggestion[] {
  const { tier, rows } = choose(h, kind, symptomId, causeId);
  const of = total(rows);

  const byCode = new Map<string, { count: number; last: number }>();
  for (const r of rows) {
    const code = codeOf(r, kind)!;
    const g = byCode.get(code) ?? { count: 0, last: -Infinity };
    g.count += r.count;
    g.last = Math.max(g.last, Date.parse(r.lastUsed));
    byCode.set(code, g);
  }

  return [...byCode.entries()]
    .filter(([code]) => !inactive.has(code))
    .sort(([a, x], [b, y]) => y.count - x.count || y.last - x.last || (a < b ? -1 : a > b ? 1 : 0))
    .slice(0, max)
    .map(([codeId, g]) => ({ codeId, confidence: confidenceOf(g.count, of, tier), tier, count: g.count, of }));
}

/** The locale key and values that explain a suggestion ("3 of the last 5 jobs on this asset"). */
export function reasonKey(s: CodeSuggestion): { key: string; values: { count: number; of: number } } {
  return { key: `codes.reason.${s.tier.toLowerCase()}`, values: { count: s.count, of: s.of } };
}
