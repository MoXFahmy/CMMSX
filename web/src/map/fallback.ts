/**
 * 0.42.0 (C24, spec §10.11): when to give up on the map's background and switch to the built-in blank style, so points, lines and the list
 * keep working with no tiles. Before the style loads: 8 s without it, or 3 style or tile errors. After it loads: 10 tile errors in a row
 * (a tile that loads starts the run again). Once switched, the blank style's own events are ignored until Try again.
 */
export const STYLE_WAIT_MS = 8_000;
export const ERRORS_BEFORE_LOAD = 3;
export const TILE_ERRORS_IN_A_ROW = 10;

export type Fallback = {
  styleLoaded(): void;
  styleError(): void;
  tileError(): void;
  tileLoaded(): void;
  /** Call on a timer: switches when the wait for the style has run out. */
  tick(): void;
  /** Try again: back to the background, with a new wait and no errors counted. */
  retry(): void;
  readonly blank: boolean;
};

export function createFallback(now: () => number): Fallback {
  let started = now();
  let loaded = false;
  let errors = 0;
  let run = 0;
  let blank = false;

  return {
    styleLoaded() { if (!blank) loaded = true; },
    styleError() {
      if (blank || loaded) return;
      if (++errors >= ERRORS_BEFORE_LOAD) blank = true;
    },
    tileError() {
      if (blank) return;
      if (!loaded) { if (++errors >= ERRORS_BEFORE_LOAD) blank = true; return; }
      if (++run >= TILE_ERRORS_IN_A_ROW) blank = true;
    },
    tileLoaded() { if (!blank) run = 0; },
    tick() { if (!blank && !loaded && now() - started >= STYLE_WAIT_MS) blank = true; },
    retry() { started = now(); loaded = false; errors = 0; run = 0; blank = false; },
    get blank() { return blank; },
  };
}
