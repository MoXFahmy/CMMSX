import { ActionIcon, AppShell, Avatar, Badge, Box, Burger, Divider, Group, Menu, NavLink, ScrollArea, Text, Tooltip, UnstyledButton, useMantineColorScheme, Modal, PasswordInput, Button, Stack, Alert, Anchor } from '@mantine/core';
import { useDisclosure, useMediaQuery } from '@mantine/hooks';
import { useEffect, useState } from 'react';
import { useForm } from '@mantine/form';
import { useQueryClient } from '@tanstack/react-query';
import { Link, Outlet, useLocation, useNavigate } from 'react-router';
import { useTranslation } from 'react-i18next';
import { DevicesModal } from './DevicesModal';
import { AccountMenuItems } from './AccountMenu';
import { useOnline } from './useOnline';
import { AlertBell, useAlerts } from '@/components/AlertBell';
import { SiteSwitch } from '@/components/SiteSwitch';
import { EmailPreferences } from '@/components/EmailPreferences';
import { SubscriptionBanner } from '@/components/SubscriptionBanner';
import { SupportLine } from '@/components/SupportLine';
import { setLoaded } from '@/support';
import { TwoStepNudge } from '@/components/TwoStepNudge';
import {
  IconLayoutDashboard, IconLayoutGrid, IconMapPin, IconBox, IconClipboardText, IconTool, IconCalendarRepeat, IconPackage, IconShoppingCart,
  IconChartBar, IconSettings, IconMoon, IconSun, IconChevronDown, IconUsers, IconCloudOff, IconCalendarWeek, IconStack2, IconSignature, IconFileCertificate, IconBeach, IconClockHour4, IconCoin, IconLayoutSidebarLeftCollapse, IconLayoutSidebarLeftExpand, IconHeartbeat, IconAlertTriangle, IconShieldLock, IconMap } from '@tabler/icons-react';
import { post } from '@/api/client';
import { P, useAuth } from '@/auth/AuthContext';
import { handleFormError, notifySuccess } from './utils';
import { menuModule } from './menuModules';
import { RAIL_WIDTH, railCollapsed, setRailCollapsed } from './rail';
import { PHONE_QUERY } from './breakpoints';
import { NameplateTracker } from '@/components/nameplate/NameplateTracker';
import { mapsOn } from '@/map/mapsOn';
import { HelpProvider } from '@/help/shell/HelpProvider';
import { HelpButton } from '@/help/shell/HelpButton';
import { useHelpDot } from '@/help/shell/useHelpDot';

type Item = { label: string; to: string; icon: typeof IconBox; perm?: string; anyPerm?: string[]; soon?: boolean; module?: string; show?: boolean };

export function AppLayout() {
  const { t } = useTranslation();
  const { me, can, terms } = useAuth();
  const { data: alerts } = useAlerts(); // the bell's own query: the CWorks support banner reads the names from it
  const [opened, { toggle, close }] = useDisclosure();
  const [pwOpen, pw] = useDisclosure();
  const [mailOpen, mailPrefs] = useDisclosure();
  const [devicesOpen, devices] = useDisclosure();
  const online = useOnline();
  const { pathname, search } = useLocation();
  const navigate = useNavigate();
  const qc = useQueryClient();
  // The links in e-mails: a sign-in alert's (/?devices=1) opens the devices dialog, a scheduled report's footer (/?emails=1) the person's e-mail
  // settings; then the address is left clean.
  useEffect(() => {
    const query = new URLSearchParams(search);
    if (query.get('devices') === '1') devices.open();
    else if (query.get('emails') === '1') mailPrefs.open();
    else return;
    navigate({ pathname, search: '' }, { replace: true });
  }, [search]); // eslint-disable-line react-hooks/exhaustive-deps
  const { colorScheme, toggleColorScheme } = useMantineColorScheme();
  // The icon-only rail is a desktop feature: the phone's burger drawer always shows the full menu.
  const [railOff, setRailOff] = useState(railCollapsed);
  const isPhone = useMediaQuery(PHONE_QUERY) ?? false;
  const mini = railOff && !isPhone;
  const toggleRail = () => { setRailOff(!railOff); setRailCollapsed(!railOff); };
  const helpDot = useHelpDot();

  const roleHome = (me?.home?.cards.length ?? 0) > 0;
  const hidden = me?.home?.hiddenModules ?? [];
  const sections: { title?: string; items: Item[] }[] = [
    // Home for people whose roles have a home page (0.22.0), today's Dashboard for the rest.
    { items: [{ label: roleHome ? t('nav.home') : t('nav.dashboard'), to: '/', icon: IconLayoutDashboard, show: roleHome || can(P.dashboardView) }] },
    { title: t('nav.operations'), items: [
      { label: terms.locations, to: '/locations', icon: IconMapPin, ...menuModule('locations') },
      { label: terms.assets, to: '/assets', icon: IconBox, ...menuModule('assets') },
      // 0.37.0: part of the Assets module, so a role that hides Assets hides this too.
      { label: t('nav.assetHealth'), to: '/assets/health', icon: IconHeartbeat, ...menuModule('assets') },
      // 0.39.0: failure modes (FMEA), also part of the Assets module.
      { label: t('nav.failureModes'), to: '/failure-modes', icon: IconAlertTriangle, ...menuModule('assets') },
      // 0.42.0: the map, while maps are on, for people who can see assets or work orders (the page shows only the layers they may see).
      { label: t('nav.map'), to: '/map', icon: IconMap, show: mapsOn(me) && (can(P.assetsView) || can(P.woView)) },
    ] },
    { title: t('nav.maintenance'), items: [
      { label: t('nav.workRequests'), to: '/work-requests', icon: IconClipboardText, ...menuModule('work-requests') },
      { label: t('nav.workOrders'), to: '/work-orders', icon: IconTool, ...menuModule('work-orders') },
      { label: t('nav.workGroups'), to: '/work-groups', icon: IconStack2, ...menuModule('work-groups') },
      { label: t('nav.permits'), to: '/permits', icon: IconShieldLock, ...menuModule('work-orders') },
      { label: t('nav.planning'), to: '/planning', icon: IconCalendarWeek, ...menuModule('planning') },
      { label: t('nav.availability'), to: '/planning/availability', icon: IconBeach, ...menuModule('availability') },
      { label: t('nav.timesheet'), to: '/planning/timesheet', icon: IconClockHour4, ...menuModule('timesheet') },
      { label: t('nav.preventive'), to: '/pm', icon: IconCalendarRepeat, ...menuModule('pm') },
      { label: t('nav.contracts'), to: '/contracts', icon: IconFileCertificate, ...menuModule('contracts') },
    ] },
    { title: t('nav.materials'), items: [
      { label: t('nav.inventory'), to: '/inventory', icon: IconPackage, ...menuModule('inventory') },
      { label: t('nav.purchasing'), to: '/purchasing', icon: IconShoppingCart, ...menuModule('purchasing') },
      { label: t('nav.myApprovals'), to: '/approvals', icon: IconSignature, ...menuModule('approvals') },
    ] },
    { title: t('nav.insights'), items: [
      { label: t('nav.reports'), to: '/reports', icon: IconChartBar, ...menuModule('reports') },
      { label: t('nav.dashboards'), to: '/dashboards', icon: IconLayoutGrid, ...menuModule('dashboards') },
      { label: t('nav.budgets'), to: '/reports/budgets', icon: IconCoin, ...menuModule('budgets') },
    ] },
    { title: t('nav.administration'), items: [
      { label: t('nav.people'), to: '/people', icon: IconUsers, ...menuModule('people') },
      { label: t('nav.settings'), to: '/settings', icon: IconSettings },
    ] },
  ];

  // The most specific item wins: Budgets (/reports/budgets) lights up instead of Reports.
  const allTo = sections.flatMap((x) => x.items.map((i) => i.to));
  const isActive = (to: string) => (to === '/' ? pathname === '/'
    : pathname.startsWith(to) && !allTo.some((o) => o !== to && o.startsWith(to) && pathname.startsWith(o)));
  const logout = async () => {
    await post('/auth/logout');
    setLoaded(undefined); // the next sign-in, maybe someone else, must not be held to this person
    // A shared phone keeps nothing of this person's jobs (the technician view's copy); their unsent changes stay for them.
    try {
      const [{ forgetUser }, store] = await Promise.all([import('@/tech/identity'), import('@/tech/store')]);
      await forgetUser(store);
    } catch { /* no IndexedDB here: nothing to forget */ }
    qc.clear();
    navigate('/login');
    window.location.reload();
  };
  const initials = (me?.user.fullName ?? '?').split(' ').map((p) => p[0]).slice(0, 2).join('').toUpperCase();

  return (
    // 0.43.0: the help shell (the "?" key and button, and the drawer loaded the first time help opens) wraps the whole frame.
    <HelpProvider variant="desktop">
    <AppShell header={{ height: 56 }} navbar={{ width: mini ? RAIL_WIDTH.collapsed : RAIL_WIDTH.full, breakpoint: 'sm', collapsed: { mobile: !opened } }} padding="lg">
      <AppShell.Header className="cmx-topbar">
        <Group h="100%" px="md" justify="space-between" wrap="nowrap">
          <Group gap="sm" wrap="nowrap">
            <Burger opened={opened} onClick={toggle} hiddenFrom="sm" size="sm" aria-label={t('common.toggleNavigation')} />
            <Box component="img" src="/favicon.svg" w={28} h={28} alt="" visibleFrom="xs" />
            <Text fw={600} visibleFrom="xs">{t('app.name')}</Text>
            <Divider orientation="vertical" visibleFrom="md" />
            <Text c="dimmed" fz="sm" visibleFrom="md" lineClamp={1} maw={260}>{me?.tenant.name}</Text>
          </Group>
          <Group gap="xs" wrap="nowrap">
            <SiteSwitch />
            <AlertBell />
            <HelpButton />
            <UnstyledButton data-help="shell.color-scheme" onClick={() => toggleColorScheme()} aria-label={t('common.toggleColorScheme')} p={6} visibleFrom="xs">
              {colorScheme === 'dark' ? <IconSun size={18} /> : <IconMoon size={18} />}
            </UnstyledButton>
            <Menu position="bottom-end" width={220}>
              <Menu.Target>
                <UnstyledButton data-help="shell.account">
                  <Group gap={8} wrap="nowrap">
                    <Avatar color="action" radius="xl" size={32}>{initials}</Avatar>
                    <Text fz="sm" fw={500} visibleFrom="sm" lineClamp={1} maw={160}>{me?.user.fullName}</Text>
                    <IconChevronDown size={14} />
                  </Group>
                </UnstyledButton>
              </Menu.Target>
              <Menu.Dropdown>
                <AccountMenuItems email={me?.user.email} inVisit={!!me?.support} techView={!!me?.employeeId} helpDot={helpDot} colorScheme={colorScheme === 'dark' ? 'dark' : 'light'} onToggleColorScheme={() => toggleColorScheme()}
                  onPassword={pw.open} onEmail={mailPrefs.open} onDevices={devices.open} onLogout={logout} />
              </Menu.Dropdown>
            </Menu>
          </Group>
        </Group>
      </AppShell.Header>
      <AppShell.Navbar data-help="shell.nav" className="cmx-rail" data-mini={mini || undefined} p="xs">
        <ScrollArea className="cmx-rail-scroll">
          {sections.map((s, i) => {
            // A role may hide items from the menu: tidying only, the pages still check permissions.
            const items = s.items.filter((it) => (it.show ?? true) && (!it.perm || can(it.perm)) && (!it.anyPerm || it.anyPerm.some((x) => can(x)))
              && !(it.module && hidden.includes(it.module)));
            if (!items.length) return null;
            return (
              <div key={i}>
                {s.title && (mini ? <div className="cmx-rail-rule" role="presentation" /> : <Text className="cmx-rail-heading" px="sm" mt="md" mb={4}>{s.title}</Text>)}
                {items.map((it) => {
                  const link = (
                    <NavLink key={it.to} component={Link} to={it.to} label={mini ? undefined : it.label} aria-label={it.label} active={isActive(it.to)} onClick={close}
                      className="cmx-rail-link" leftSection={<it.icon size={18} stroke={1.6} />} style={it.soon ? { opacity: 0.6 } : undefined}
                      rightSection={it.soon && !mini ? <Badge size="xs" variant="default">{t('nav.soon')}</Badge> : undefined} />
                  );
                  return mini ? <Tooltip key={it.to} label={it.label} position="right" withArrow>{link}</Tooltip> : link;
                })}
              </div>
            );
          })}
        </ScrollArea>
        <div className="cmx-rail-foot" data-desktop>
          <Tooltip label={railOff ? t('nav.expand') : t('nav.collapse')} position="right" withArrow disabled={!mini}>
            <ActionIcon variant="subtle" className="cmx-rail-toggle" onClick={toggleRail} aria-label={railOff ? t('nav.expand') : t('nav.collapse')} aria-pressed={railOff}>
              {railOff ? <IconLayoutSidebarLeftExpand size={18} className="mirror-rtl" /> : <IconLayoutSidebarLeftCollapse size={18} className="mirror-rtl" />}
            </ActionIcon>
          </Tooltip>
          {!mini && <Text fz="xs" className="cmx-rail-foot-text">{railOff ? t('nav.expand') : t('nav.collapse')}</Text>}
        </div>
      </AppShell.Navbar>
      <AppShell.Main data-help-crop="main">
        <SupportLine support={me?.support} names={alerts?.supportVisits ?? me?.supportVisits} />
        <SubscriptionBanner subscription={me?.subscription} inVisit={!!me?.support} timeZone={me?.tenant.settings.timeZone} />
        <TwoStepNudge />
        {!online && (
          <Alert color="orange" icon={<IconCloudOff size={18} />} mb="md" title={t('offline.title')}>
            {t('offline.body')}
            {me?.employeeId && (
              <> <Anchor href="/tech/" onClick={() => { try { localStorage.removeItem('cmms.tech.mode'); } catch { /* private mode */ } }}>{t('offline.techView')}</Anchor></>
            )}
          </Alert>
        )}
        <Outlet />
      </AppShell.Main>
      <ChangePasswordModal opened={pwOpen} onClose={pw.close} />
      <EmailPreferences opened={mailOpen} onClose={mailPrefs.close} />
      <DevicesModal opened={devicesOpen} onClose={devices.close} />
      <NameplateTracker />
    </AppShell>
    </HelpProvider>
  );
}

function ChangePasswordModal({ opened, onClose }: { opened: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const form = useForm({ initialValues: { currentPassword: '', newPassword: '' } });
  const submit = form.onSubmit(async (v) => {
    try {
      await post('/auth/change-password', v);
      notifySuccess(t('auth.passwordChanged'));
      form.reset();
      onClose();
    } catch (e) { handleFormError(form, e); }
  });
  return (
    <Modal opened={opened} onClose={onClose} title={t('common.changePassword')}>
      <form onSubmit={submit}>
        <Stack>
          <PasswordInput data-help="account.password.current" label={t('auth.currentPassword')} required {...form.getInputProps('currentPassword')} />
          <PasswordInput data-help="account.password.new" label={t('auth.newPassword')} required {...form.getInputProps('newPassword')} />
          <Group justify="flex-end"><Button variant="default" onClick={onClose}>{t('common.cancel')}</Button><Button data-help="account.password.save" type="submit">{t('common.save')}</Button></Group>
        </Stack>
      </form>
    </Modal>
  );
}
