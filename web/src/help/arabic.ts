/**
 * D7: the Latin words Arabic help text may keep. They are every entry of the server's `ArabicCoverageTests.KeptLatin`
 * (server/FourC.Cmms.Tests/ArabicCoverageTests.cs; arabic.test.ts checks the copy), the help abbreviations, and the units.
 */
export const KEPT_LATIN: readonly string[] = [
  'multipart/form-data', 'yyyy-mm-dd', 'Africa/Cairo', '4CSQL', 'CMX', 'CWorks', 'MTBF', 'MTTR', 'JPEG', 'PNG', 'WebP', 'WebM', 'MOV', 'PDF',
  'Excel', 'Word', 'xlsx', 'csv', 'json', 'modifiedSince', 'ISO', 'RPN', 'FMEA',
  'QR', 'PM', 'KPI', 'AI', 'GPS', 'API', 'WO', 'PO', 'PR', 'LOTO', 'PTW',
  'kW', 'kWh', 'V', 'A', 'Hz', 'bar', 'psi', 'rpm', 'mm', 'cm', 'm', 'km', 'kg', 'L', 'h', 'min',
];

/** The least share of Arabic letters an Arabic help text needs (spec §9). */
export const ARABIC_MIN_SHARE = 0.7;

const escape = (s: string) => s.replace(/[.*+?^${}()|[\]\\/]/g, '\\$&');
// Longest first, so "kWh" goes before "kW" can split it.
const KEPT = [...KEPT_LATIN].sort((a, b) => b.length - a.length).map((w) => new RegExp(`(?<![A-Za-z])${escape(w)}(?![A-Za-z])`, 'g'));
const LETTER = /\p{L}/u;
const ARABIC_LETTER = /\p{Script=Arabic}/u;

/**
 * The share of Arabic letters among the letters of an Arabic text, after removing `[[key]]` labels, `{{name}}` values, `**` marks and the
 * kept-Latin words; null when no letter is left (such a text passes).
 */
export function arabicShare(text: string): number | null {
  let s = text.replace(/\[\[[^\]]*\]\]/g, ' ').replace(/\{\{[^}]*\}\}/g, ' ').replace(/\*\*/g, ' ');
  for (const re of KEPT) s = s.replace(re, ' ');
  const letters = [...s].filter((c) => LETTER.test(c));
  if (letters.length === 0) return null;
  return letters.filter((c) => ARABIC_LETTER.test(c)).length / letters.length;
}
