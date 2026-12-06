import { describe, expect, it } from 'vitest';
import { createFallback } from './fallback';

/** 0.42.0 (C24, spec §10.11): the map falls back to the built-in blank style when its background can't load. */
const clock = () => {
  let t = 0;
  return { now: () => t, at: (ms: number) => { t = ms; } };
};

describe('map background fallback', () => {
  it('switches on a style error once 8 s pass without the style loading, not before', () => {
    const c = clock();
    const f = createFallback(c.now);
    f.styleError();
    expect(f.blank).toBe(false);
    c.at(7_999); f.tick();
    expect(f.blank).toBe(false);
    c.at(8_000); f.tick();
    expect(f.blank).toBe(true);
  });

  it('switches when the style has not loaded in 8 s, with no error at all', () => {
    const c = clock();
    const f = createFallback(c.now);
    c.at(8_000); f.tick();
    expect(f.blank).toBe(true);
  });

  it('switches at once on 3 style or tile errors before the style loads', () => {
    const f = createFallback(clock().now);
    f.styleError(); f.tileError();
    expect(f.blank).toBe(false);
    f.styleError();
    expect(f.blank).toBe(true);
    const g = createFallback(clock().now);
    g.tileError(); g.tileError(); g.tileError();
    expect(g.blank).toBe(true);
  });

  it('stays on the background after 2 errors and then a load, also past 8 s', () => {
    const c = clock();
    const f = createFallback(c.now);
    f.styleError(); f.tileError();
    f.styleLoaded();
    c.at(20_000); f.tick();
    expect(f.blank).toBe(false);
  });

  it('switches after 10 tile errors in a row once loaded, not 9', () => {
    const f = createFallback(clock().now);
    f.styleLoaded();
    for (let i = 0; i < 9; i++) f.tileError();
    expect(f.blank).toBe(false);
    f.tileError();
    expect(f.blank).toBe(true);
  });

  it('starts the run again when a tile loads', () => {
    const f = createFallback(clock().now);
    f.styleLoaded();
    for (let i = 0; i < 9; i++) f.tileError();
    f.tileLoaded();
    for (let i = 0; i < 9; i++) f.tileError();
    expect(f.blank).toBe(false);
  });

  it('starts over on Try again: the 8 s and the counts', () => {
    const c = clock();
    const f = createFallback(c.now);
    c.at(8_000); f.tick();
    expect(f.blank).toBe(true);
    f.retry();
    expect(f.blank).toBe(false);
    c.at(15_999); f.tick();
    expect(f.blank).toBe(false);
    f.styleError(); f.styleError();
    expect(f.blank).toBe(false);
    c.at(16_000); f.tick();
    expect(f.blank).toBe(true);
  });

  it('ignores the blank style\'s own events once switched', () => {
    const f = createFallback(clock().now);
    f.tileError(); f.tileError(); f.tileError();
    f.styleLoaded();
    expect(f.blank).toBe(true);
  });
});
