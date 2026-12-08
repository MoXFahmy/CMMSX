import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';

/**
 * The technician shell's markup that a render cannot reach here (the header and the Sync page need the phone's whole context): read from
 * the source, as the bundle rules do (Task 5 fix round 1).
 */
const read = (path: string) => readFileSync(fileURLToPath(new URL(path, import.meta.url)), 'utf8');
const app = read('./TechApp.tsx');
const css = read('../styles.css');

describe('the header\'s Online/Offline badge on a narrow phone (Task 5 fix round 1, I2)', () => {
  const header = app.slice(app.indexOf('function Header()'), app.indexOf('function NightToggle()'));

  it('puts the narrow-phone classes on the badge and its label, in the header only', () => {
    expect(header).toContain('className="tech-badge" classNames={{ label: \'tech-badge-label\' }}');
    expect(app.split('tech-badge-label').length - 1).toBe(1);
  });

  it('hides the label below 25em the visually-hidden way, so a screen reader still reads it, with no script', () => {
    const block = css.match(/@media \(max-width: 25em\) \{([\s\S]*?)\n\}/)?.[1] ?? '';
    const label = block.match(/\.tech-badge-label \{([^}]*)\}/)?.[1] ?? '';
    for (const rule of ['position: absolute', 'width: 1px', 'height: 1px', 'overflow: hidden', 'clip: rect(0 0 0 0)', 'white-space: nowrap']) {
      expect(label).toContain(rule);
    }
    expect(label).not.toMatch(/display:\s*none|visibility:\s*hidden/);
    expect(block).toMatch(/\.tech-badge \.mantine-Badge-section \{ margin-inline-end: 0; \}/); // the icon alone, centred
    expect(header).not.toMatch(/useMediaQuery|matchMedia/);
  });
});

describe('the Sync page\'s help rows (Task 5 fix round 1, S1)', () => {
  const rows = app.slice(app.indexOf('function HelpRows()'), app.indexOf('function Header()'));

  it('anchors "Help and guides" and "What\'s new" for the guides, beside the help pictures\' row', () => {
    expect(rows).toMatch(/to="\/tech\/help" fz="sm" data-help="tech\.sync\.help">\{t\('help\.menuItem'\)\}/);
    expect(rows).toMatch(/to="\/tech\/help\/new" fz="sm" data-help="tech\.sync\.whats-new">/);
    expect(rows).toContain('<HelpPicturesRow'); // its own anchor, tech.sync.help-pictures, is pinned in HelpPicturesRow.test.tsx
  });
});
