import type { TFunction } from 'i18next';

/** Who must use two-step sign-in (0.30.0): the groups an organization can tick, as the server names them. */
export const TWO_STEP_GROUPS = ['administrators', 'approvers', 'buyers', 'everyone'] as const;
export type TwoStepGroup = (typeof TWO_STEP_GROUPS)[number];

/** The ticked groups in the server's order; unknown names drop out, and "everyone" stands alone because it covers the others. */
export function toGroups(names: readonly string[]): TwoStepGroup[] {
  const set = new Set(names);
  if (set.has('everyone')) return ['everyone'];
  return TWO_STEP_GROUPS.filter((g) => set.has(g));
}

/** Ticks or unticks one group. Ticking "everyone" clears the rest; ticking another while "everyone" is on replaces it. */
export function toggleGroup(current: readonly string[], group: TwoStepGroup, on: boolean): TwoStepGroup[] {
  if (group === 'everyone') return on ? ['everyone'] : [];
  const base = current.filter((g) => g !== 'everyone' && g !== group);
  return toGroups(on ? [...base, group] : base);
}

export const sameGroups = (a: readonly string[], b: readonly string[]) => toGroups(a).join() === toGroups(b).join();

export const groupLabelKey = (g: TwoStepGroup) => `twoStep.group.${g}`;
export const groupHintKey = (g: TwoStepGroup) => `twoStep.hint.${g}`;

/** The weekly reminder for administrators: the server decides (`nudge`), and a dismissal hides it for this visit. */
export const showNudge = (me: { twoStep?: { nudge: boolean } } | null | undefined, dismissed: boolean) => !dismissed && me?.twoStep?.nudge === true;

/** The preview's sentence, each number with its own plural forms (E5): "1 person will be asked …; 2 already use it." */
export const countsText = (t: TFunction, c: { asked: number; already: number }): string =>
  t('twoStep.counts', { asked: t('twoStep.asked', { count: c.asked }), already: t('twoStep.already', { count: c.already }) });
