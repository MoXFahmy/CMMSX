import { ActionIcon, AppShell, Burger, Group, NavLink, ScrollArea, Text, Tooltip } from '@mantine/core';
import { useDisclosure } from '@mantine/hooks';
import { IconBuildingStore, IconHistory, IconLogout, IconTrash, IconUsers } from '@tabler/icons-react';
import { Link, Outlet, useLocation, useNavigate } from 'react-router';
import { notifications } from '@mantine/notifications';
import { errorText, operatorApi, type OperatorMe, type OperatorRole } from './api';
import { NewCodesBanner } from './NewCodesBanner';
import { signOutEnded } from './session';

type Item = { label: string; to: string; icon: typeof IconUsers; owner?: boolean };

const ITEMS: Item[] = [
  { label: 'Clients', to: '/operator', icon: IconBuildingStore },
  { label: 'Deletions', to: '/operator/deletions', icon: IconTrash },
  { label: 'Operators', to: '/operator/operators', icon: IconUsers, owner: true },
  { label: 'Log', to: '/operator/log', icon: IconHistory },
];

/** The rail's items for a role: Support doesn't see Operators. */
export const railItems = (role: OperatorRole): Item[] => ITEMS.filter((i) => !i.owner || role === 'Owner');

/** The console's frame: the graphite rail with Clients, Deletions, Operators (Owners) and Log; the signed-in operator and Sign out at the bottom. */
export function Shell({ me, onSignedOut }: { me: OperatorMe; onSignedOut: () => void }) {
  const [opened, { toggle, close }] = useDisclosure();
  const { pathname } = useLocation();
  const navigate = useNavigate();
  // The most specific item wins; a client's page belongs to Clients.
  const isActive = (to: string) => (to === '/operator' ? pathname === '/operator' || pathname.startsWith('/operator/clients/') : pathname.startsWith(to));
  const signOut = async () => {
    try { await operatorApi('/auth/sign-out', { method: 'POST', json: {} }); }
    catch (e) {
      // Still signed in (no signal, or the server failed): say so rather than showing a signed-out console that isn't.
      if (!signOutEnded(e)) { notifications.show({ color: 'red', title: "You're still signed in", message: `Sign out didn't go through. ${errorText(e)}` }); return; }
    }
    onSignedOut();
    navigate('/operator/sign-in', { replace: true });
  };
  return (
    <AppShell header={{ height: 56 }} navbar={{ width: 232, breakpoint: 'sm', collapsed: { mobile: !opened } }} padding="lg">
      <AppShell.Header className="cmx-topbar">
        <Group h="100%" px="md" gap="sm" wrap="nowrap">
          <Burger opened={opened} onClick={toggle} hiddenFrom="sm" size="sm" aria-label="Toggle navigation" />
          <img src="/favicon.svg" width={28} height={28} alt="" />
          <Text fw={600}>CMX Console</Text>
        </Group>
      </AppShell.Header>
      <AppShell.Navbar className="cmx-rail" p="xs">
        <ScrollArea className="cmx-rail-scroll">
          {railItems(me.role).map((it) => (
            <NavLink key={it.to} component={Link} to={it.to} label={it.label} active={isActive(it.to)} onClick={close} className="cmx-rail-link"
              leftSection={<it.icon size={18} stroke={1.6} />} />
          ))}
        </ScrollArea>
        <div className="cmx-rail-foot">
          <div style={{ flex: 1, minWidth: 0 }}>
            <Text fz="sm" fw={500} lineClamp={1} style={{ color: 'var(--cmx-rail-on-active)' }}>{me.fullName}</Text>
            <Text fz="xs" lineClamp={1} className="cmx-rail-foot-text">{me.role}</Text>
          </div>
          <Tooltip label="Sign out" withArrow>
            <ActionIcon variant="subtle" className="cmx-rail-toggle" onClick={signOut} aria-label="Sign out"><IconLogout size={18} /></ActionIcon>
          </Tooltip>
        </div>
      </AppShell.Navbar>
      <AppShell.Main><NewCodesBanner me={me} /><Outlet /></AppShell.Main>
    </AppShell>
  );
}
