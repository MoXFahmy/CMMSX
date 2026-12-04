import type { Criticality, HealthSettingsDoc } from '@/api/types';

/** The four levels a matrix cell can take, lowest first. */
export const MATRIX_LEVELS: Criticality[] = ['Low', 'Medium', 'High', 'Critical'];
/** The weights of the eight contributors (age, preventive maintenance, breakdowns, readings, backlog, downtime, cost, checklist steps). */
export const DEFAULT_WEIGHTS = [3, 2, 3, 2, 1, 2, 1, 1];
export const DEFAULT_MRR_PERCENT = 30;

/** Where a cell sits in the 25-cell list: likelihood-major, (likelihood - 1) x 5 + (consequence - 1). */
export const matrixIndex = (consequence: number, likelihood: number) => (likelihood - 1) * 5 + (consequence - 1);

/** The default matrix, the same as the server's `CriticalityMatrix.BuildDefault`: by p = consequence x likelihood, up to 4 Low, 5 to 9 Medium, 10 to 14 High, 15 and over Critical. A new list every call. */
export function defaultMatrix(): Criticality[] {
  const cells: Criticality[] = [];
  for (let likelihood = 1; likelihood <= 5; likelihood++)
    for (let consequence = 1; consequence <= 5; consequence++) {
      const p = consequence * likelihood;
      cells.push(p <= 4 ? 'Low' : p <= 9 ? 'Medium' : p <= 14 ? 'High' : 'Critical');
    }
  return cells;
}

/** What is wrong with the weights, as a locale key, or null when they are good: eight whole numbers from 0 to 10 (a blank, '' , is not one), not all zero. */
export function validateWeights(weights: readonly (number | string | null | undefined)[]): string | null {
  if (weights.length !== 8) return 'healthSettings.errWeightCount';
  const numbers = weights.map((w) => (typeof w === 'number' ? w : null));
  if (numbers.some((w) => w === null || !Number.isInteger(w) || w < 0 || w > 10)) return 'healthSettings.errWeightRange';
  return numbers.every((w) => w === 0) ? 'healthSettings.errNoWeight' : null;
}

/** Saving is only allowed once the form shows what the server holds (never the defaults it started with), and not while a save or a recalculation runs. */
export const canSave = (seeded: boolean, busy: 'save' | 'run' | null) => seeded && busy === null;

/**
 * The form's first values: the server's settings, taken once (copies, so editing never changes the cached ones). After that, null: a refetch
 * (window focus, after a save) never replaces what the person is editing.
 */
export const seedDraft = (seeded: boolean, doc: HealthSettingsDoc | undefined) =>
  seeded || !doc ? null : { weights: [...doc.weights], matrix: [...doc.matrix], mrrFlagPercent: doc.mrrFlagPercent };
