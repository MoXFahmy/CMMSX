import { describe, expect, it } from 'vitest';
import { focusOnClose, HELP_DRAWER, openerFor, OTHER_OPEN, otherOpen, type PageElement } from './panel';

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
  const body = button('body');
  const inside = button('a guide row in the drawer');
  const skip = (el: Fake) => el === body || el === inside;

  it('remembers the control that opened help, but not the page body or nothing', () => {
    const help = button('?');
    expect(openerFor(false, null, help, skip)).toBe(help);
    expect(openerFor(false, null, body, skip)).toBeNull();
    expect(openerFor(false, null, null, skip)).toBeNull();
  });

  it('keeps the first opener while help is open: opening another guide from inside the drawer does not replace it', () => {
    const help = button('?');
    expect(openerFor(true, help, inside, skip)).toBe(help);
    expect(openerFor(true, help, button('Do it now'), skip)).toBe(help);
    expect(openerFor(true, null, button('Do it now'), skip)).toBeNull();
  });

  it('gives focus back while the opener is still on the page and focus was in the drawer or nowhere', () => {
    const help = button('?');
    expect(focusOnClose(help, true)).toBe(help);
    expect(focusOnClose(button('Do it now', false), true)).toBeNull(); // gone with the page it was on
    expect(focusOnClose(help, false)).toBeNull(); // the person has moved on to the page: focus stays there
    expect(focusOnClose(null, true)).toBeNull();
  });
});
