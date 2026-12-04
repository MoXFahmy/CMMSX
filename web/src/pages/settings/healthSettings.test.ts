import { describe, expect, it } from 'vitest';
import { defaultMatrix, matrixIndex, validateWeights, canSave, seedDraft, DEFAULT_WEIGHTS, MATRIX_LEVELS } from './healthSettings';
import type { HealthSettingsDoc } from '@/api/types';

describe('weights', () => {
  it('accepts the defaults', () => {
    expect(DEFAULT_WEIGHTS).toEqual([3, 2, 3, 2, 1, 2, 1, 1]);
    expect(validateWeights(DEFAULT_WEIGHTS)).toBeNull();
  });
  it('refuses all zeros', () => {
    expect(validateWeights([0, 0, 0, 0, 0, 0, 0, 0])).not.toBeNull();
  });
  it('allows a single weight when the rest are zero', () => {
    expect(validateWeights([0, 0, 0, 0, 0, 0, 0, 1])).toBeNull();
  });
  it('refuses 11, a negative, a fraction and a blank', () => {
    expect(validateWeights([3, 2, 3, 2, 1, 2, 1, 11])).not.toBeNull();
    expect(validateWeights([-1, 2, 3, 2, 1, 2, 1, 1])).not.toBeNull();
    expect(validateWeights([1.5, 2, 3, 2, 1, 2, 1, 1])).not.toBeNull();
    expect(validateWeights([3, 2, 3, 2, 1, 2, 1, ''])).not.toBeNull();
  });
  it('accepts 0 and 10 at the edges', () => {
    expect(validateWeights([10, 0, 0, 0, 0, 0, 0, 0])).toBeNull();
  });
  it('needs eight weights', () => {
    expect(validateWeights([1, 1, 1])).not.toBeNull();
  });
});

describe('default matrix (the server default, cell by cell)', () => {
  // CriticalityMatrix.BuildDefault: likelihood-major, index (likelihood - 1) x 5 + (consequence - 1); p = c x l: up to 4 Low, 5-9 Medium, 10-14 High, 15 and over Critical.
  const L = 'Low', M = 'Medium', H = 'High', C = 'Critical';
  const server = [
    L, L, L, L, M, // likelihood 1
    L, L, M, M, H, // likelihood 2
    L, M, M, H, C, // likelihood 3
    L, M, H, C, C, // likelihood 4
    M, H, C, C, C, // likelihood 5
  ];
  it('equals the server default in all 25 cells', () => {
    const m = defaultMatrix();
    expect(m).toHaveLength(25);
    expect(m).toEqual(server);
  });
  it('indexes a cell at (likelihood - 1) x 5 + (consequence - 1)', () => {
    expect(matrixIndex(1, 1)).toBe(0);
    expect(matrixIndex(5, 1)).toBe(4);
    expect(matrixIndex(1, 2)).toBe(5);
    expect(matrixIndex(5, 5)).toBe(24);
    expect(defaultMatrix()[matrixIndex(3, 5)]).toBe('Critical');
  });
  it('returns a new list each time, so editing one never changes the default', () => {
    const a = defaultMatrix(); a[0] = 'Critical';
    expect(defaultMatrix()[0]).toBe('Low');
  });
  it('lists the four levels', () => {
    expect(MATRIX_LEVELS).toEqual(['Low', 'Medium', 'High', 'Critical']);
  });
});

describe('saving needs the server settings first', () => {
  it('is off until the form was filled from the server, and while a save or run is going', () => {
    expect(canSave(false, null)).toBe(false);
    expect(canSave(true, 'save')).toBe(false);
    expect(canSave(true, 'run')).toBe(false);
    expect(canSave(true, null)).toBe(true);
  });
});

describe('the form takes the server settings once', () => {
  const doc: HealthSettingsDoc = { weights: [5, 2, 3, 2, 1, 2, 1, 1], matrix: defaultMatrix(), mrrFlagPercent: 45 };
  it('fills an unseeded form from the server, with copies it can edit', () => {
    const draft = seedDraft(false, doc);
    expect(draft).toEqual({ weights: [5, 2, 3, 2, 1, 2, 1, 1], matrix: defaultMatrix(), mrrFlagPercent: 45 });
    draft!.weights[0] = 9; draft!.matrix[0] = 'Critical';
    expect(doc.weights[0]).toBe(5);
    expect(doc.matrix[0]).toBe('Low');
  });
  it('waits for the settings to load', () => {
    expect(seedDraft(false, undefined)).toBeNull();
  });
  it('never refills a seeded form, so a refetch (window focus, after a save) keeps unsaved edits', () => {
    expect(seedDraft(true, doc)).toBeNull();
    expect(seedDraft(true, { ...doc, mrrFlagPercent: 99 })).toBeNull();
  });
});
