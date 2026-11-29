import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';
import { DEFAULT_THEME } from '@mantine/core';
import { theme } from './theme';

const tokens = readFileSync(fileURLToPath(new URL('./tokens.css', import.meta.url)), 'utf8');
const darkBlock = tokens.slice(tokens.indexOf("[data-mantine-color-scheme='dark']"));

describe('Control Room theme', () => {
  it('re-tunes the status colours to the tone strong colours', () => {
    expect(theme.colors?.red?.[6]).toBe('#C42B1C');
    expect(theme.colors?.orange?.[6]).toBe('#D9650F');
    expect(theme.colors?.yellow?.[6]).toBe('#F2C200');
    expect(theme.colors?.teal?.[6]).toBe('#0B7A8F');
    expect(theme.colors?.cyan?.[6]).toBe('#0B7A8F');
    expect(theme.colors?.green?.[6]).toBe('#1E7B3A');
    expect(theme.colors).toHaveProperty('yellow');
    expect(theme.autoContrast).toBe(true);
  });
  it('uses the action blue as primary and the night palette for dark', () => {
    expect(theme.primaryColor).toBe('action');
    expect(theme.colors?.action?.[6]).toBe('#1F5BD8');
    expect(theme.colors?.action?.[7]).toBe('#1949B0');
    expect(theme.colors?.dark?.[7]).toBe('#0E1217');
    expect(theme.colors?.dark?.[6]).toBe('#161C23');
    expect(theme.colors?.dark?.[4]).toBe('#29323D');
    expect(theme.colors?.dark?.[0]).toBe('#E6EBF0');
    for (const name of ['action', 'gray', 'dark', 'red', 'orange', 'yellow', 'teal', 'cyan', 'green'])
      expect(theme.colors?.[name]).toHaveLength(10);
  });
  it('uses IBM Plex with Arabic fallback, 4 px corners and 600 headings', () => {
    expect(theme.fontFamily).toMatch(/^"IBM Plex Sans"/);
    expect(theme.fontFamily).toContain('"IBM Plex Sans Arabic"');
    expect(theme.fontFamilyMonospace).toMatch(/^"IBM Plex Mono"/);
    expect(theme.defaultRadius).toBe(4);
    expect(theme.radius?.md).toBe('6px');
    expect(theme.headings?.fontWeight).toBe('600');
  });
  it('defines the light and night tokens', () => {
    expect(tokens).toContain('--cmx-canvas: #EEF1F4');
    expect(tokens).toContain('--cmx-action: #1F5BD8');
    expect(tokens).toContain('--cmx-stopped: #C42B1C');
    expect(darkBlock).toContain('--cmx-canvas: #0E1217');
    expect(darkBlock).toContain('--cmx-action: #5B8DEF');
  });
  it('makes the light variant of a status colour the tone chip', () => {
    const r = theme.variantColorResolver!({ color: 'red', variant: 'light', theme: DEFAULT_THEME });
    expect(r.background).toBe('var(--cmx-stopped-bg)');
    expect(r.color).toBe('var(--cmx-stopped-fg)');
  });
  it('keeps the on-action ink on filled action buttons (near-black on the night blue)', () => {
    const r = theme.variantColorResolver!({ color: 'action', variant: 'filled', theme: DEFAULT_THEME });
    expect(r.color).toBe('var(--cmx-on-action)');
    expect(tokens).toContain('--cmx-on-action: #FFFFFF');
    expect(darkBlock).toContain('--cmx-on-action: #08101F');
  });
});
