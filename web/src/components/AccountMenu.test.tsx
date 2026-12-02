import { Menu } from '@mantine/core';
import { describe, expect, it } from 'vitest';
import { renderHtml } from '@/test/render';
import { AccountMenuItems } from './AccountMenu';

const noop = () => {};
const menu = (inVisit: boolean, email = 'sam@example.test') => renderHtml(
  <Menu opened withinPortal={false} transitionProps={{ duration: 0 }}>
    <Menu.Target><button type="button">Me</button></Menu.Target>
    <Menu.Dropdown>
      <AccountMenuItems email={email} inVisit={inVisit} techView={false} onPassword={noop} onEmail={noop} onDevices={noop} onLogout={noop} />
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
