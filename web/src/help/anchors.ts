/**
 * The help anchor scanner (0.43.0, D3, C5): finds the `data-help` anchors the guides and the picture pipeline point at, in the source text.
 * An anchor is always one literal string, so a scan of the source is enough to list them and to see where one is missing or repeated.
 */
export type SourceFile = { path: string; text: string };

/** The four literal forms of D3; the anchor is the first group that matched (the brace and object-key forms allow either quote). */
export const ANCHOR_FORMS: RegExp[] = [
  /(?<!\[)data-help="([^"]+)"/g, // data-help="x" (a selector such as input[data-help="x"] is not an anchor)
  /data-help=\{\s*(?:'([^']+)'|"([^"]+)")\s*\}/g, // data-help={'x'}
  /['"]data-help['"]\s*:\s*(?:'([^']+)'|"([^"]+)")/g, // 'data-help': 'x'
  /\bhelpFirst\(\s*[^'"]*?,\s*(?:'([^']+)'|"([^"]+)")\s*\)/g, // helpFirst(<expr>, 'x')
];

/** Every anchor with the paths where it appears, one entry per appearance. */
export function anchorsIn(files: SourceFile[]): Map<string, string[]> {
  const found = new Map<string, string[]>();
  for (const { path, text } of files) {
    for (const form of ANCHOR_FORMS) {
      for (const m of text.matchAll(new RegExp(form.source, form.flags))) {
        const anchor = m.slice(1).find((g) => g !== undefined);
        if (anchor === undefined) continue;
        found.set(anchor, [...(found.get(anchor) ?? []), path]);
      }
    }
  }
  return found;
}

const lineOf = (text: string, index: number) => text.slice(0, index).split('\n').length;

/** `"<path>:<line>"` for every `data-help={…}` or `'data-help': …` whose value is not a single string literal (C5). */
export function nonLiteralAnchors(files: SourceFile[]): string[] {
  const bad: string[] = [];
  for (const { path, text } of files) {
    for (const m of text.matchAll(/data-help=\{/g)) {
      if (!/^data-help=\{\s*(['"])[^'"]*\1\s*\}/.test(text.slice(m.index))) bad.push(`${path}:${lineOf(text, m.index)}`);
    }
    for (const m of text.matchAll(/['"]data-help['"]\s*:/g)) {
      if (!/^['"]data-help['"]\s*:\s*(['"])[^'"]*\1/.test(text.slice(m.index))) bad.push(`${path}:${lineOf(text, m.index)}`);
    }
  }
  return bad;
}

/** The scanner and `helpFirst` themselves: they spell the forms out, they carry no anchor. */
const MACHINERY = ['src/help/anchors.ts', 'src/help/shell/anchor.ts'];

/** The files a scan reads: every `.ts` and `.tsx` under `src/` except tests, `src/test/`, the guides (which name anchors, not carry them) and the scanner's own files. Paths are relative to `web/`. */
export function sourceFiles(files: SourceFile[]): SourceFile[] {
  return files
    .map((f) => ({ path: f.path.replace(/^\/+/, ''), text: f.text }))
    .filter(({ path }) => path.startsWith('src/') && /\.tsx?$/.test(path) && !/\.test\.[^/]*$/.test(path) && !path.startsWith('src/test/') && !path.startsWith('src/help/guides/') && !MACHINERY.includes(path));
}
