import { describe, expect, it } from 'vitest';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import { groupHintKey, groupLabelKey, sameGroups, showNudge, toggleGroup, toGroups, TWO_STEP_GROUPS } from './twoStepRule';

const lookup = (tree: unknown, key: string) => key.split('.').reduce<unknown>((o, k) => (o as Record<string, unknown> | undefined)?.[k], tree);

describe('who must use two-step (0.30.0)', () => {
  it('toGroups collapses "everyone" and keeps the server order', () => {
    expect(toGroups(['administrators', 'everyone'])).toEqual(['everyone']);
    expect(toGroups(['buyers', 'administrators'])).toEqual(['administrators', 'buyers']);
    expect(toGroups(['bosses'])).toEqual([]);
  });

  it('ticking everyone clears the others, and ticking another replaces everyone', () => {
    expect(toggleGroup(['buyers'], 'everyone', true)).toEqual(['everyone']);
    expect(toggleGroup(['everyone'], 'everyone', false)).toEqual([]);
    expect(toggleGroup(['everyone'], 'approvers', true)).toEqual(['approvers']);
    expect(toggleGroup(['approvers', 'buyers'], 'approvers', false)).toEqual(['buyers']);
    expect(sameGroups(['buyers', 'approvers'], ['approvers', 'buyers'])).toBe(true);
    expect(sameGroups([], ['buyers'])).toBe(false);
  });

  it('has a label and a hint for every group, in both languages', () => {
    for (const tree of [en, ar]) {
      for (const g of TWO_STEP_GROUPS) {
        expect(typeof lookup(tree, groupLabelKey(g))).toBe('string');
        expect(typeof lookup(tree, groupHintKey(g))).toBe('string');
      }
      for (const k of ['title', 'intro', 'save', 'counts', 'nudge', 'nudgeLink', 'nudgeDismiss', 'lastChanged']) expect(typeof lookup(tree, `twoStep.${k}`)).toBe('string');
    }
  });

  it('shows the weekly reminder only when the server asks and it was not dismissed', () => {
    expect(showNudge({ twoStep: { nudge: true } }, false)).toBe(true);
    expect(showNudge({ twoStep: { nudge: true } }, true)).toBe(false);
    expect(showNudge({ twoStep: { nudge: false } }, false)).toBe(false);
    expect(showNudge(null, false)).toBe(false);
    expect(showNudge({}, false)).toBe(false);
  });
});
