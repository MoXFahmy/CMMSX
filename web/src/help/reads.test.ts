import { describe, expect, it } from 'vitest';
import { noteRead, READ_EVENT } from './reads';
import { readIds, type HelpStore } from './shell/seen';

const store = (): HelpStore & { data: Map<string, string> } => {
  const data = new Map<string, string>();
  return { data, getItem: (k) => data.get(k) ?? null, setItem: (k, v) => { data.set(k, v); } };
};

describe('marking a guide read (fix round 1)', () => {
  it('marks it read and tells this tab, whose ticks re-read on the event (the storage event reaches only the other tabs)', () => {
    const s = store();
    const target = new EventTarget();
    const seen: string[] = [];
    target.addEventListener(READ_EVENT, () => seen.push(readIds(s).join(',')));
    noteRead('wo-close', s, target);
    noteRead('wo-start', s, target);
    // Each event comes after the guide is stored, so a listener reading the store sees it.
    expect(seen).toEqual(['wo-close', 'wo-close,wo-start']);
  });

  it('tells this tab even when the browser keeps nothing (private mode)', () => {
    const target = new EventTarget();
    let told = 0;
    target.addEventListener(READ_EVENT, () => { told += 1; });
    noteRead('wo-close', { getItem: () => null, setItem: () => { throw new Error('quota'); } }, target);
    expect(told).toBe(1);
  });
});
