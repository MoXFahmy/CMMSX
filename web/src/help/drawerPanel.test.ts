import { describe, expect, it, vi } from 'vitest';
import {
  DRAWER_DIALOG, focusOnClose, focusOnOpen, handlePanelKey, OTHER_OPEN, otherOpen, SEARCH_FIELD, shouldCloseHelp,
  type DrawerRoot, type EscState, type PageElement,
} from './drawerPanel';
import type { KeyTarget } from './shell/keys';
import { HELP_DRAWER } from './shell/panel';

/** A fake event target: an element with a tag, and `closest` finding a typing ancestor only when `inField`. */
const el = (tagName: string, opts: { editable?: boolean; inField?: boolean; role?: string } = {}): KeyTarget => ({
  tagName,
  isContentEditable: opts.editable ?? false,
  getAttribute: (n: string) => (n === 'role' ? opts.role ?? null : null),
  closest: (s: string) => (opts.inField && s.includes('[role=combobox]') ? {} : null),
});
const div = el('DIV');

describe('Esc with the drawer beside the page (fix rounds 2 and 4)', () => {
  const PAGE: EscState = { inHelp: false, otherOpen: false };
  const esc = (target: KeyTarget, over: Partial<EscState> = {}, isComposing = false) =>
    shouldCloseHelp({ key: 'Escape', isComposing, target }, { ...PAGE, ...over });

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

  it('does nothing mid-composition or for other keys', () => {
    expect(esc(div, {}, true)).toBe(false);
    expect(shouldCloseHelp({ key: 'Enter', target: div }, PAGE)).toBe(false);
    expect(shouldCloseHelp({ key: '?', target: div }, { ...PAGE, inHelp: true })).toBe(false);
  });

  it('reads the page only for an Esc: other keys and an Esc mid-composition never look for dialogs (fix round 4, item 3)', () => {
    const readPage = vi.fn(() => PAGE);
    const close = vi.fn();
    handlePanelKey({ key: 'a', target: div }, readPage, close);
    handlePanelKey({ key: 'Tab', target: div }, readPage, close);
    handlePanelKey({ key: 'Escape', isComposing: true, target: div }, readPage, close);
    expect(readPage).not.toHaveBeenCalled();
    expect(close).not.toHaveBeenCalled();
    handlePanelKey({ key: 'Escape', target: div }, readPage, close);
    expect(readPage).toHaveBeenCalledTimes(1);
    expect(close).toHaveBeenCalledTimes(1);
  });

  it('keeps it open when the page says another dialog takes the Esc', () => {
    const close = vi.fn();
    handlePanelKey({ key: 'Escape', target: div }, () => ({ inHelp: false, otherOpen: true }), close);
    expect(close).not.toHaveBeenCalled();
  });
});

/** A fake element: inside the help drawer or not, shown or hidden (display: none has no client rects). */
const node = (opts: { inHelp?: boolean; shown?: boolean } = {}): PageElement => ({
  closest: (s: string) => (s === HELP_DRAWER && opts.inHelp ? {} : null),
  getClientRects: () => ({ length: opts.shown === false ? 0 : 1 }),
});

describe('what else is open on the page (fix round 2)', () => {
  it('counts a shown dialog, popover, menu or list that is not help\'s own', () => {
    expect(OTHER_OPEN.split(',')).toEqual(['[role=dialog]', '[role=alertdialog]', '[role=menu]', '[role=listbox]']);
    expect(otherOpen([node()])).toBe(true);
    expect(otherOpen([node({ inHelp: true }), node()])).toBe(true);
  });

  it('leaves out the help drawer\'s own dialog and anything hidden', () => {
    expect(otherOpen([])).toBe(false);
    expect(otherOpen([node({ inHelp: true })])).toBe(false);
    expect(otherOpen([node({ shown: false })])).toBe(false);
  });
});

type Fake = { name: string; isConnected: boolean };
const button = (name: string, isConnected = true): Fake => ({ name, isConnected });

describe('giving focus back to what opened help (fix round 2)', () => {
  it('gives focus back while the opener is still on the page and focus was in the drawer or nowhere', () => {
    const help = button('?');
    expect(focusOnClose(help, true)).toBe(help);
    expect(focusOnClose(button('Do it now', false), true)).toBeNull(); // gone with the page it was on
    expect(focusOnClose(help, false)).toBeNull(); // the person has moved on to the page: focus stays there
    expect(focusOnClose(null, true)).toBeNull();
  });
});

describe('moving focus into the drawer when it opens beside the page (fix round 4, item 1)', () => {
  const search = button('search field');
  const dialog = button('the drawer\'s dialog');
  const outside = button('? on the page');
  /** A fake drawer root holding `inside` (what `contains` finds) and answering the two selectors with what it has. */
  const root = (has: { search?: boolean; dialog?: boolean }, inside: Fake[] = []): DrawerRoot<Fake> => ({
    contains: (n) => inside.includes(n as Fake),
    querySelector: (s) => (s === SEARCH_FIELD && has.search ? search : s === DRAWER_DIALOG && has.dialog ? dialog : null),
  });

  it('looks for the search field by its data-help name and for Mantine\'s dialog section', () => {
    expect(SEARCH_FIELD).toBe('input[data-help="help.search"]');
    expect(DRAWER_DIALOG).toBe('section[role=dialog]');
  });

  it('goes to the search field on This screen', () => {
    expect(focusOnOpen(root({ search: true, dialog: true }), outside)).toBe(search);
  });

  it('goes to the drawer\'s dialog when there is no search field (a guide, or still loading)', () => {
    expect(focusOnOpen(root({ dialog: true }), outside)).toBe(dialog);
    expect(focusOnOpen(root({ dialog: true }), null)).toBe(dialog);
  });

  it('never takes focus that is already inside the drawer, so a later render does not move it', () => {
    expect(focusOnOpen(root({ search: true, dialog: true }, [dialog]), dialog)).toBeNull();
    expect(focusOnOpen(root({ search: true, dialog: true }, [search]), search)).toBeNull();
  });

  it('does nothing without a drawer or anything to focus in it', () => {
    expect(focusOnOpen<Fake>(null, outside)).toBeNull();
    expect(focusOnOpen(root({}), outside)).toBeNull();
  });
});
