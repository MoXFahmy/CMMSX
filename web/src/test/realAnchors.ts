import { anchorsIn, nonLiteralAnchors, sourceFiles } from '../help/anchors';

/**
 * The real source as the anchor tests read it (0.44.0, P29): every `.ts` and `.tsx` under `src/`, filtered by `sourceFiles`, with the anchors
 * found in it and the sites whose anchor is not one literal. Both `anchors.test.ts` (Help 1) and `desktopAnchors.test.ts` (Help 2) call this,
 * so the glob, the scan and the "exactly once" count live in one place.
 */
export function loadRealAnchors() {
  const sources = Object.entries(import.meta.glob(['/src/**/*.ts', '/src/**/*.tsx'], { query: '?raw', import: 'default', eager: true }) as Record<string, string>)
    .map(([path, text]) => ({ path, text }));
  const real = sourceFiles(sources);
  return { real, all: anchorsIn(real), nonLiteral: nonLiteralAnchors(real) };
}

/** The wanted anchors that are not in the source exactly once, each as `"<anchor> x<count>"`; empty when all are. */
export function notExactlyOnce(wanted: string[], all: Map<string, string[]>): string[] {
  return wanted.filter((a) => (all.get(a) ?? []).length !== 1).map((a) => `${a} x${(all.get(a) ?? []).length}`);
}
