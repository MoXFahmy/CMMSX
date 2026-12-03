import { describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { renderHtml, withoutStyles } from '@/test/render';
import { CodeSuggestions } from './CodeSuggestions';
import type { CodeSuggestion } from './codeSuggest';

const suggestions: CodeSuggestion[] = [
  { codeId: 'c-high', confidence: 'High', tier: 'Asset', count: 4, of: 6 },
  { codeId: 'c-medium', confidence: 'Medium', tier: 'Model', count: 3, of: 9 },
  { codeId: 'c-low', confidence: 'Low', tier: 'Organization', count: 2, of: 40 },
];
const names = { 'c-high': 'BRG · Bearing worn', 'c-medium': 'SEAL · Seal leak', 'c-low': 'OTH · Other' };

/** The opening tag of the chip for one confidence level. */
const chip = (html: string, level: string) => html.match(new RegExp(`<[^>]*data-confidence="${level}"[^>]*>`))?.[0] ?? '';

describe('code suggestion chips (0.31.0)', () => {
  it('CodeSuggestions renders three levels differently and presets nothing', () => {
    const onPick = vi.fn();
    const html = renderHtml(<CodeSuggestions suggestions={suggestions} names={names} onPick={onPick} />);

    // High is a filled badge, medium an outlined one, low plain dimmed text; each is a button.
    expect(chip(html, 'High')).toMatch(/^<button/);
    expect(chip(html, 'High')).toContain('data-variant="filled"');
    expect(chip(html, 'Medium')).toMatch(/^<button/);
    expect(chip(html, 'Medium')).toContain('data-variant="outline"');
    expect(chip(html, 'Low')).toMatch(/^<button/);
    expect(chip(html, 'Low')).not.toMatch(/data-variant="(filled|outline)"/);

    // Each shows its code and carries its reason as the accessible name.
    for (const n of Object.values(names)) expect(html).toContain(n);
    expect(chip(html, 'High')).toContain('4 of the last 6 jobs on this asset');
    expect(chip(html, 'Medium')).toContain('3 of 9 jobs on this model');
    expect(chip(html, 'Low')).toContain('2 of 40 jobs in the organization');

    // Nothing is chosen for the person: no pick is made and no chip shows as chosen.
    expect(onPick).not.toHaveBeenCalled();
    expect(html).not.toContain('aria-pressed="true"');
  });

  it('shows nothing when there is nothing to suggest', () => {
    expect(withoutStyles(renderHtml(<CodeSuggestions suggestions={[]} names={{}} onPick={() => {}} />))).toBe('');
  });

  it('CodeSuggestions in Arabic reads right to left', async () => {
    const before = i18n.language;
    await i18n.changeLanguage('ar');
    try {
      const html = renderHtml(<CodeSuggestions suggestions={suggestions} names={names} onPick={() => {}} />);
      expect(html).toContain('dir="rtl"');
      expect(chip(html, 'High')).toContain('4 من آخر 6 أعمال على هذا الأصل');
    } finally { await i18n.changeLanguage(before); }
    expect(renderHtml(<CodeSuggestions suggestions={suggestions} names={names} onPick={() => {}} />)).toContain('dir="ltr"');
  });
});
