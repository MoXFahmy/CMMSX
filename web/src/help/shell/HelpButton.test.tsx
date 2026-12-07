import { describe, expect, it, vi } from 'vitest';
import { renderHtml } from '@/test/render';
import { HelpButton } from './HelpButton';
import { HelpProvider } from './HelpProvider';

const state = vi.hoisted(() => ({ dot: false }));
// The dot is read from localStorage after the first render; here it is set directly.
vi.mock('./useHelpDot', () => ({ useHelpDot: () => state.dot }));

const button = (dot: boolean) => {
  state.dot = dot;
  const html = renderHtml(<HelpProvider variant="desktop"><HelpButton /></HelpProvider>);
  return html.match(/<button[^>]*data-help="shell\.help"[^>]*>/)?.[0] ?? '';
};
/** The technician header's "?" (F1): its button, and the whole markup. */
const phone = (dot: boolean) => {
  state.dot = dot;
  const html = renderHtml(<HelpProvider variant="phone"><HelpButton phone /></HelpProvider>);
  return { html, button: html.match(/<button[^>]*data-help="tech\.shell\.help"[^>]*>/)?.[0] ?? '' };
};

describe('the top bar\'s "?" (fix round 1)', () => {
  it('says there is something new while the dot shows, not only by its colour', () => {
    expect(button(true)).toContain('aria-label="Help for this screen, with something new in What&#x27;s new"');
    expect(button(false)).toContain('aria-label="Help for this screen"');
  });
});

describe('the technician header\'s "?" (Task 5, F1)', () => {
  it('is a 48 px icon named for this screen, saying so too while the What\'s new dot shows', () => {
    expect(phone(false).button).toContain('aria-label="Help for this screen"');
    expect(phone(false).button).toContain('--ai-size:calc(3rem * var(--mantine-scale))');
    expect(phone(true).button).toContain('aria-label="Help for this screen, with something new in What&#x27;s new"');
    expect(phone(false).html).not.toContain('data-help="shell.help"');
  });
});
