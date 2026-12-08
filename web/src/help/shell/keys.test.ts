import { describe, expect, it, vi } from 'vitest';
import { isTyping, onHelpKey, shouldOpenHelp, type HelpKey, type KeyTarget } from './keys';

/** A fake event target: an element with a tag, and `closest` finding a typing ancestor only when `inField` (Review Focus 3, D26). */
const el = (tagName: string, opts: { editable?: boolean; inField?: boolean; role?: string } = {}): KeyTarget => ({
  tagName,
  isContentEditable: opts.editable ?? false,
  getAttribute: (n: string) => (n === 'role' ? opts.role ?? null : null),
  closest: (s: string) => (opts.inField && s.includes('[role=combobox]') ? {} : null),
});
const div = el('DIV');

describe('the help key (D26, Review Focus 3)', () => {
  it('opens for ?, the Arabic ؟ and F1 outside a field', () => {
    expect(shouldOpenHelp({ key: '?', target: div })).toBe(true);
    expect(shouldOpenHelp({ key: '؟', target: div })).toBe(true);
    expect(shouldOpenHelp({ key: 'F1', target: div })).toBe(true);
    expect(shouldOpenHelp({ key: '?', target: null })).toBe(true);
  });

  it('reads the character typed, not the key\'s place: ? on any layout, never Shift on the US slash key (carry-over 6)', () => {
    // Real presses carry `code` too; the rule must not look at it. On a German keyboard ? is Shift+ß (code Minus), and Shift on the key
    // where the US slash sits types _.
    const german = { key: '?', code: 'Minus', shiftKey: true, target: div };
    const germanSlashKey = { key: '_', code: 'Slash', shiftKey: true, target: div };
    const arabic = { key: '؟', code: 'Slash', shiftKey: true, target: div };
    expect(shouldOpenHelp(german)).toBe(true);
    expect(shouldOpenHelp(germanSlashKey)).toBe(false);
    expect(shouldOpenHelp(arabic)).toBe(true);
  });

  it('never takes the key from a field, an editable text, a combobox or the signature pad', () => {
    for (const tag of ['INPUT', 'TEXTAREA', 'SELECT', 'CANVAS', 'input']) expect(shouldOpenHelp({ key: '?', target: el(tag) }), tag).toBe(false);
    expect(shouldOpenHelp({ key: '?', target: el('DIV', { editable: true }) })).toBe(false);
    expect(shouldOpenHelp({ key: '؟', target: el('SPAN', { inField: true }) })).toBe(false);
    expect(shouldOpenHelp({ key: '?', target: el('DIV', { role: 'combobox' }) })).toBe(false);
    expect(shouldOpenHelp({ key: '?', target: el('DIV', { role: 'textbox' }) })).toBe(false);
    expect(shouldOpenHelp({ key: 'F1', target: el('INPUT') })).toBe(false);
  });

  it('never opens with Ctrl, Meta or Alt held', () => {
    expect(shouldOpenHelp({ key: '?', ctrlKey: true, target: div })).toBe(false);
    expect(shouldOpenHelp({ key: '?', metaKey: true, target: div })).toBe(false);
    expect(shouldOpenHelp({ key: '?', altKey: true, target: div })).toBe(false);
    expect(shouldOpenHelp({ key: 'F1', ctrlKey: true, target: div })).toBe(false);
  });

  it('leaves / and other keys alone', () => {
    expect(shouldOpenHelp({ key: '/', target: div })).toBe(false);
    expect(shouldOpenHelp({ key: 'h', target: div })).toBe(false);
    expect(shouldOpenHelp({ key: 'Escape', target: div })).toBe(false);
  });
});

describe('the typing rule (shared with the drawer\'s Esc, drawerPanel.ts)', () => {
  it('uses the same typing rule as the help key', () => {
    for (const t of [el('INPUT'), el('DIV', { editable: true }), el('SPAN', { inField: true }), el('DIV', { role: 'textbox' })]) {
      expect(isTyping(t)).toBe(true);
      expect(shouldOpenHelp({ key: '?', target: t })).toBe(false);
    }
    expect(isTyping(div)).toBe(false);
    expect(isTyping(null)).toBe(false);
  });
});

describe('the window\'s key handler (Task 5, ruling 5)', () => {
  /** A key press with a spy for preventDefault, and the spy for opening help. */
  const press = (e: HelpKey) => {
    const preventDefault = vi.fn();
    const open = vi.fn();
    onHelpKey({ ...e, preventDefault }, open);
    return { prevented: preventDefault.mock.calls.length, opened: open.mock.calls.length };
  };

  it('cancels the browser\'s own use of every key that opens help, not only F1', () => {
    for (const e of [{ key: '?', target: div }, { key: '؟', target: div }, { key: 'F1', target: div }])
      expect(press(e), e.key).toEqual({ prevented: 1, opened: 1 });
    const germanSlashKey = { key: '_', code: 'Slash', shiftKey: true, target: div };
    expect(press(germanSlashKey), 'Shift on the German slash key types _').toEqual({ prevented: 0, opened: 0 });
  });

  it('leaves a key that does not open help alone: typing in a field, a modifier held, another key', () => {
    for (const e of [{ key: '?', target: el('INPUT') }, { key: '؟', target: el('SPAN', { inField: true }) }, { key: '?', ctrlKey: true, target: div }, { key: 'h', target: div }])
      expect(press(e), e.key).toEqual({ prevented: 0, opened: 0 });
  });
});
