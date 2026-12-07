import { Menu } from '@mantine/core';
import { describe, expect, it } from 'vitest';
import { renderHtml } from '@/test/render';
import { AccountMenuItems } from './AccountMenu';

const noop = () => {};
const menu = (inVisit: boolean, email = 'sam@example.test', extra: { techView?: boolean; helpDot?: boolean; toggle?: boolean } = {}) => renderHtml(
  <Menu opened withinPortal={false} transitionProps={{ duration: 0 }}>
    <Menu.Target><button type="button">Me</button></Menu.Target>
    <Menu.Dropdown>
      <AccountMenuItems email={email} inVisit={inVisit} techView={extra.techView ?? false} helpDot={extra.helpDot}
        colorScheme="light" onToggleColorScheme={extra.toggle ? noop : undefined}
        onPassword={noop} onEmail={noop} onDevices={noop} onLogout={noop} />
    </Menu.Dropdown>
  </Menu>,
);
const ACCOUNT_ITEMS = ['Change password', 'E-mail notifications', 'Signed-in devices', 'Two-step sign-in'];

describe('the user menu (0.30.1)', () => {
  it("leaves out the account's address and its own settings in a CWorks support visit", () => {
    const html = menu(true, 'support-1a2b@support.invalid');
    expect(html).not.toContain('support.invalid');
    for (const item of ACCOUNT_ITEMS) expect(html).not.toContain(item);
    // The language switch and Log out stay.
    expect(html).toContain('العربية');
    expect(html).toContain('Log out');
  });

  it('shows them to everyone else', () => {
    const html = menu(false);
    expect(html).toContain('sam@example.test');
    for (const item of ACCOUNT_ITEMS) expect(html).toContain(item);
    expect(html).toContain('العربية');
    expect(html).toContain('Log out');
  });
});

describe('the user menu\'s help item (0.43.0, test 18)', () => {
  it('shows Help and guides to everyone, also in a support visit, above Technician view', () => {
    for (const inVisit of [true, false]) {
      const html = menu(inVisit, 'sam@example.test', { techView: true });
      expect(html).toContain('Help and guides');
      expect(html).toContain('href="/help"');
      expect(html).toContain('data-help="shell.help-menu"');
      expect(html.indexOf('Help and guides')).toBeLessThan(html.indexOf('Technician view'));
    }
  });

  it('carries the What\'s new dot only when there is something unseen', () => {
    expect(menu(false, 'sam@example.test', { helpDot: true })).toContain('mantine-Indicator-indicator');
    expect(menu(false, 'sam@example.test', { helpDot: false })).not.toContain('mantine-Indicator');
    // The dot has words for a screen reader too (fix round 1), and the dot itself is hidden from it.
    expect(menu(false, 'sam@example.test', { helpDot: true })).toMatch(/<span[^>]*mantine-VisuallyHidden[^>]*>Something new in What&#x27;s new<\/span>/);
    expect(menu(false, 'sam@example.test', { helpDot: true })).toMatch(/<(?:div|span)[^>]*(?:aria-hidden="true"[^>]*mantine-Indicator-root|mantine-Indicator-root[^>]*aria-hidden="true")/);
    expect(menu(false, 'sam@example.test', { helpDot: false })).not.toContain('Something new');
    expect(menu(false)).not.toContain('mantine-Indicator');
  });

  it('marks the version label so the help pictures hide it (D43)', () => {
    expect(menu(false)).toMatch(/<div[^>]*data-help-mask[^>]*>Version /);
  });
});

describe('the user menu\'s light and dark item (layout fix 1, 0.43.0)', () => {
  it('holds the toggle, hidden from xs up (the header button shows there), when given a handler', () => {
    const html = menu(false, 'sam@example.test', { toggle: true });
    expect(html).toContain('Switch between light and dark');
    expect(html).toMatch(/<button[^>]*mantine-hidden-from-xs[^>]*>(?:(?!<\/button>).)*Switch between light and dark/s);
  });

  it('leaves it out without a handler', () => {
    expect(menu(false)).not.toContain('Switch between light and dark');
  });

  it('shows it in a support visit too (dark mode is allowed there)', () => {
    const html = menu(true, 'support-1a2b@support.invalid', { toggle: true });
    expect(html).toContain('Switch between light and dark');
  });
});
