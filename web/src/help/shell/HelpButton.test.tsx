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

describe('the top bar\'s "?" (fix round 1)', () => {
  it('says there is something new while the dot shows, not only by its colour', () => {
    expect(button(true)).toContain('aria-label="Help for this screen, with something new in What&#x27;s new"');
    expect(button(false)).toContain('aria-label="Help for this screen"');
  });
});
