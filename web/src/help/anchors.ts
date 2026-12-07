/**
 * The help anchor scanner (0.43.0, D3, C5): finds the `data-help` anchors the guides and the picture pipeline point at, in the source text.
 * An anchor is always one literal string, so a scan of the source is enough to list them and to see where one is missing or repeated.
 */
export type SourceFile = { path: string; text: string };

/**
 * The forms of D3. `site` finds every place that sets a `data-help` anchor; `literal` reads the anchor at that place (the first group that
 * matched) and does not match when the value is not one string literal. A site without a literal is listed by `nonLiteralAnchors` and never
 * counted by `anchorsIn`, so the two always agree. `helpFirst(<index>, 'x')` is the fourth form: its arguments are read with brackets and
 * strings balanced (`helpFirstAnchor`), because the index can be any expression.
 */
export const ANCHOR_FORMS: { site: RegExp; literal: RegExp }[] = [
  // data-help="x", data-help='x' and data-help={'x'} (a selector such as input[data-help="x"], and data-help-crop or -mask, are not anchors)
  {
    site: /(?<![[\w-])data-help\s*=/g,
    literal: /^data-help\s*=\s*(?:"([^"\n]+)"|'([^'\n]+)'|\{\s*(?:'([^'\n]+)'|"([^"\n]+)")\s*\})/,
  },
  // 'data-help': 'x', the object-key form, only when the literal is the whole value (followed by , } or ))
  {
    site: /(['"])data-help\1\s*:/g,
    literal: /^(?:'data-help'|"data-help")\s*:\s*(?:'([^'\n]+)'|"([^"\n]+)")\s*(?=[,})])/,
  },
];
const HELP_FIRST = /\bhelpFirst\s*\(/g;

/**
 * The top-level arguments of the call whose `(` is at `open`, read with (), [] and {} balanced and strings skipped, so an index such as
 * `rows.slice(0, i).length` is one argument and the call ends at its own `)`. Null when the call never closes.
 */
function callArguments(text: string, open: number): string[] | null {
  const args: string[] = [];
  let depth = 0;
  let start = open + 1;
  for (let i = open + 1; i < text.length; i++) {
    const c = text[i];
    if (c === "'" || c === '"' || c === '`') {
      for (i++; i < text.length && text[i] !== c; i++) if (text[i] === '\\') i++;
      continue;
    }
    if (c === '(' || c === '[' || c === '{') depth++;
    else if (c === ']' || c === '}') depth--;
    else if (c === ')') {
      if (depth === 0) { args.push(text.slice(start, i)); return args; }
      depth--;
    } else if (c === ',' && depth === 0) { args.push(text.slice(start, i)); start = i + 1; }
  }
  return null;
}

/** The anchor of the `helpFirst(` call at `index`: its second and last argument when that is one string literal, else null. */
function helpFirstAnchor(text: string, index: number): string | null {
  const args = callArguments(text, text.indexOf('(', index));
  if (args === null || args.length !== 2) return null;
  const m = /^\s*(?:'([^'\n\\]+)'|"([^"\n\\]+)")\s*$/.exec(args[1]);
  return m ? (m[1] ?? m[2]) : null;
}

type Site = { index: number; anchor: string | null };

/** Every `data-help` site of one file, in the order they appear, with its anchor, or null when the value is not one literal. */
function sitesOf(text: string): Site[] {
  const sites: Site[] = [];
  for (const form of ANCHOR_FORMS) {
    for (const m of text.matchAll(new RegExp(form.site.source, form.site.flags))) {
      const lit = form.literal.exec(text.slice(m.index));
      sites.push({ index: m.index, anchor: lit ? (lit.slice(1).find((g) => g !== undefined) ?? null) : null });
    }
  }
  for (const m of text.matchAll(new RegExp(HELP_FIRST.source, HELP_FIRST.flags))) sites.push({ index: m.index, anchor: helpFirstAnchor(text, m.index) });
  return sites.sort((a, b) => a.index - b.index);
}

/** Every anchor with the paths where it appears, one entry per appearance. */
export function anchorsIn(files: SourceFile[]): Map<string, string[]> {
  const found = new Map<string, string[]>();
  for (const { path, text } of files) {
    for (const { anchor } of sitesOf(text)) if (anchor !== null) found.set(anchor, [...(found.get(anchor) ?? []), path]);
  }
  return found;
}

const lineOf = (text: string, index: number) => text.slice(0, index).split('\n').length;

/**
 * `"<path>:<line>"` for every `data-help` attribute, `'data-help'` key or `helpFirst(…)` call whose anchor is not one string literal (C5):
 * a variable, a template, a condition, a sum such as `'a' + b`, or a `helpFirst` without its two arguments.
 */
export function nonLiteralAnchors(files: SourceFile[]): string[] {
  return files.flatMap(({ path, text }) => sitesOf(text).filter((s) => s.anchor === null).map((s) => `${path}:${lineOf(text, s.index)}`));
}

/** The scanner and `helpFirst` themselves: they spell the forms out, they carry no anchor. */
const MACHINERY = ['src/help/anchors.ts', 'src/help/shell/anchor.ts'];

/** The files a scan reads: every `.ts` and `.tsx` under `src/` except tests, `src/test/`, the guides (which name anchors, not carry them) and the scanner's own files. Paths are relative to `web/`. */
export function sourceFiles(files: SourceFile[]): SourceFile[] {
  return files
    .map((f) => ({ path: f.path.replace(/^\/+/, ''), text: f.text }))
    .filter(({ path }) => path.startsWith('src/') && /\.tsx?$/.test(path) && !/\.test\.[^/]*$/.test(path) && !path.startsWith('src/test/') && !path.startsWith('src/help/guides/') && !MACHINERY.includes(path));
}
