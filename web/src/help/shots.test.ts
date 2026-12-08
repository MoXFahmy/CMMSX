import { statSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';
import { readHelpSources } from '../build/helpContent';
import { checkShots } from './guard';
import type { Lang } from './types';

/**
 * Guard group 6 (D5): the help pictures against the real guides and manifests. It is red until the controller's capture writes the
 * pictures and the two manifests; implementers never run it (it stays out of every test filter), and release.sh needs it green.
 */
const helpDir = fileURLToPath(new URL('.', import.meta.url));

/** A picture's size on disk, or null when the file is not there. */
const file = (lang: Lang, path: string): { bytes: number } | null => {
  try {
    return { bytes: statSync(join(helpDir, 'shots', lang, path)).size };
  } catch {
    return null;
  }
};

describe('the help pictures (guard group 6)', () => {
  it('give every step\'s shot an entry, a file and its anchor\'s box in both languages, within the size limits, with no entry left over', () => {
    const { sources, problems } = readHelpSources(helpDir);
    expect(problems).toEqual([]);
    expect(checkShots(sources.guides.map((g) => g.json), sources.manifests, file)).toEqual([]);
  });
});
