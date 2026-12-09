import { Box, Indicator, Menu, VisuallyHidden } from '@mantine/core';
import { Link } from 'react-router';
import { useTranslation } from 'react-i18next';
import { IconDeviceMobile, IconDevices, IconHelp, IconKey, IconLogout, IconMail, IconMoon, IconShieldLock, IconSun } from '@tabler/icons-react';
import { LanguageSwitch } from './LanguageSwitch';
import { appVersionLabel } from './utils';

/**
 * The user menu's items (the avatar at the top right). In a CWorks support visit (<c>inVisit</c>, 0.30.1) the account's address (the hidden
 * account's internal one) and its own settings (password, e-mail notifications, devices, two-step: all refused in a visit) are left out; the
 * language switch and Log out stay. Dark mode is the header's own button; below the `xs` breakpoint (a 360 px phone, where the header has no room for it) it is the item here instead (layout fix 1, 0.43.0), also in a visit. "Help and guides" (0.43.0) shows to everyone, also in a
 * visit, with the What's new dot (`helpDot`) while there is something unseen.
 */
export function AccountMenuItems({ email, inVisit, techView, helpDot, colorScheme, onToggleColorScheme, onPassword, onEmail, onDevices, onLogout }: {
  email: string | null | undefined; inVisit: boolean; techView: boolean; helpDot?: boolean;
  colorScheme?: 'light' | 'dark'; onToggleColorScheme?: () => void;
  onPassword: () => void; onEmail: () => void; onDevices: () => void; onLogout: () => void;
}) {
  const { t } = useTranslation();
  return (
    <>
      {!inVisit && <Menu.Label>{email}</Menu.Label>}
      <Box data-help="account.menu.language" px="sm" py={6}><LanguageSwitch /></Box>
      {onToggleColorScheme && (
        <Menu.Item hiddenFrom="xs" leftSection={colorScheme === 'dark' ? <IconSun size={16} /> : <IconMoon size={16} />} onClick={onToggleColorScheme}>
          {t('common.toggleColorScheme')}
        </Menu.Item>
      )}
      {!inVisit && (
        <>
          <Menu.Item data-help="account.menu.password" leftSection={<IconKey size={16} />} onClick={onPassword}>{t('common.changePassword')}</Menu.Item>
          <Menu.Item data-help="account.menu.email" leftSection={<IconMail size={16} />} onClick={onEmail}>{t('email.myTitle')}</Menu.Item>
          <Menu.Item data-help="account.menu.devices" leftSection={<IconDevices size={16} />} onClick={onDevices}>{t('devices.title')}</Menu.Item>
          <Menu.Item data-help="account.menu.two-step" leftSection={<IconShieldLock size={16} />} component={Link} to="/account/two-step">{t('twoStep.title')}</Menu.Item>
        </>
      )}
      <Menu.Item component={Link} to="/help" data-help="shell.help-menu" leftSection={<IconHelp size={16} />}
        rightSection={helpDot ? <Indicator inline size={8} color="red" position="middle-center" aria-hidden><Box w={8} h={8} /></Indicator> : undefined}>
        {t('help.menuItem')}
        {/* The dot's words for a screen reader (the dot alone is only seen). */}
        {helpDot && <VisuallyHidden>{t('help.newDot')}</VisuallyHidden>}
      </Menu.Item>
      {techView && (
        <Menu.Item leftSection={<IconDeviceMobile size={16} />} component="a" href="/tech/"
          onClick={() => { try { localStorage.removeItem('cmms.tech.mode'); } catch { /* private mode */ } }}>{t('tech.title')}</Menu.Item>
      )}
      <Menu.Divider />
      <Menu.Item color="red" leftSection={<IconLogout size={16} />} onClick={onLogout}>{t('common.logout')}</Menu.Item>
      <Menu.Divider />
      {/* D43: the help pictures hide the version (data-help-mask), so a release doesn't change every picture. */}
      <Menu.Label data-help-mask>{appVersionLabel(t)}</Menu.Label>
    </>
  );
}
