import { describe, expect, it } from 'vitest';
import { HELP_DRAWER, openerFor } from './panel';

describe('the drawer\'s marker', () => {
  it('is the attribute HelpDrawer puts on its root', () => {
    expect(HELP_DRAWER).toBe('[data-help-drawer]');
  });
});

type Fake = { name: string; isConnected: boolean };
const button = (name: string, isConnected = true): Fake => ({ name, isConnected });

describe('remembering what opened help (fix rounds 2 and 4)', () => {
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
});
