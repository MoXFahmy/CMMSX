import { describe, expect, it } from 'vitest';
import { isTyping, shouldCloseHelp, shouldOpenHelp, type EscState, type KeyTarget } from './keys';

/** A fake event target: an element with a tag, and `closest` finding a typing ancestor only when `inField` (Review Focus 3, D26). */
const el = (tagName: string, opts: { editable?: boolean; inField?: boolean; role?: string } = {}): KeyTarget => ({
  tagName,
  isContentEditable: opts.editable ?? false,
  getAttribute: (n: string) => (n === 'role' ? opts.role ?? null : null),
  closest: (s: string) => (opts.inField && s.includes('[role=combobox]') ? {} : null),
});
const div = el('DIV');

describe('the help key (D26, Review Focus 3)', () => {
  it('opens for ?, the Arabic ؟, Shift+/ by its code and F1 outside a field', () => {
    expect(shouldOpenHelp({ key: '?', target: div })).toBe(true);
    expect(shouldOpenHelp({ key: '؟', target: div })).toBe(true);
    expect(shouldOpenHelp({ key: '/', code: 'Slash', shiftKey: true, target: div })).toBe(true);
    expect(shouldOpenHelp({ key: 'F1', target: div })).toBe(true);
    expect(shouldOpenHelp({ key: '?', target: null })).toBe(true);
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

  it('leaves / without Shift and other keys alone', () => {
    expect(shouldOpenHelp({ key: '/', code: 'Slash', target: div })).toBe(false);
    expect(shouldOpenHelp({ key: '/', code: 'Slash', shiftKey: false, target: div })).toBe(false);
    expect(shouldOpenHelp({ key: 'h', target: div })).toBe(false);
    expect(shouldOpenHelp({ key: 'Escape', target: div })).toBe(false);
  });
});

describe('Esc with the drawer beside the page (fix round 2)', () => {
  const OPEN: EscState = { panelOpen: true, inHelp: false, otherOpen: false };
  const esc = (target: KeyTarget, over: Partial<EscState> = {}, isComposing = false) =>
    shouldCloseHelp({ key: 'Escape', isComposing, target }, { ...OPEN, ...over });

  it('closes it from the page body when nothing else is open', () => {
    expect(esc(el('BODY'))).toBe(true);
    expect(esc(div)).toBe(true);
    expect(esc(null)).toBe(true);
  });

  it('leaves an Esc in a page text field to the field', () => {
    for (const tag of ['INPUT', 'TEXTAREA', 'SELECT', 'CANVAS']) expect(esc(el(tag)), tag).toBe(false);
    expect(esc(el('DIV', { editable: true }))).toBe(false);
    expect(esc(el('SPAN', { inField: true }))).toBe(false);
    expect(esc(el('DIV', { role: 'combobox' }))).toBe(false);
    expect(esc(el('DIV', { role: 'textbox' }))).toBe(false);
  });

  it('leaves an Esc to a dialog, popover or menu open on the page', () => {
    expect(esc(div, { otherOpen: true })).toBe(false);
    expect(esc(el('BUTTON'), { otherOpen: true })).toBe(false);
  });

  it('closes it from inside the drawer, even from its search field and with something else open', () => {
    expect(esc(el('BUTTON'), { inHelp: true })).toBe(true);
    expect(esc(el('INPUT'), { inHelp: true })).toBe(true);
    expect(esc(el('INPUT'), { inHelp: true, otherOpen: true })).toBe(true);
  });

  it('does nothing while help is shut or full-width on a phone-sized window (Mantine\'s Esc there), mid-composition, or for other keys', () => {
    expect(esc(div, { panelOpen: false })).toBe(false);
    expect(esc(el('INPUT'), { panelOpen: false, inHelp: true })).toBe(false);
    expect(esc(div, {}, true)).toBe(false);
    expect(shouldCloseHelp({ key: 'Enter', target: div }, OPEN)).toBe(false);
    expect(shouldCloseHelp({ key: '?', target: div }, { ...OPEN, inHelp: true })).toBe(false);
  });

  it('uses the same typing rule as the help key', () => {
    for (const t of [el('INPUT'), el('DIV', { editable: true }), el('SPAN', { inField: true }), el('DIV', { role: 'textbox' })]) {
      expect(isTyping(t)).toBe(true);
      expect(shouldOpenHelp({ key: '?', target: t })).toBe(false);
    }
    expect(isTyping(div)).toBe(false);
    expect(isTyping(null)).toBe(false);
  });
});
