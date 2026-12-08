import { Anchor, Box, Button, Center, Divider, Drawer, Group, Loader, Paper, Stack, Text, Title, UnstyledButton } from '@mantine/core';
import { IconArrowLeft, IconArrowRight, IconChevronLeft, IconChevronRight, IconPin } from '@tabler/icons-react';
import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useLocation } from 'react-router';
import { useAuth } from '@/auth/AuthContext';
import { LazyFailedInline } from '@/components/LazyBoundary';
import { useHelpContent, useRetryHelp } from './content';
import { FocusOnOpen, usePanelKeys } from './drawerPanel';
import { GuideView } from './GuideView';
import { suggestedPath } from './paths';
import { useHelpPlace } from './place';
import { useMarkRead, useReadIds } from './reads';
import { drawerGuides } from './screenGuides';
import { SearchBox } from './SearchBox';
import { useHelp } from './shell/HelpProvider';
import { useHelpDot } from './shell/useHelpDot';
import { StartCard } from './StartCard';
import type { TFn } from './text';
import type { Guide, HelpContent } from './types';

type BodyProps = {
  content: HelpContent;
  pathname: string;
  /** The last guide opened (kept on top while it is one of the guides for `pathname`). */
  pinned: string | null;
  /** The guide shown in the drawer, or null for the screen's list. */
  guideId: string | null;
  perms: string[] | null;
  onOpenGuide: (id: string | null) => void;
  onClose: () => void;
  /** True while the newest What's new is unseen (the dot). */
  unseen?: boolean;
};

function GuideRow({ guide, pin, onOpen }: { guide: Guide; pin?: boolean; onOpen: (id: string) => void }) {
  const { i18n } = useTranslation();
  const Chevron = i18n.dir() === 'rtl' ? IconChevronLeft : IconChevronRight;
  return (
    <UnstyledButton onClick={() => onOpen(guide.id)} px="xs" py={6} style={{ borderRadius: 8 }}>
      <Group gap="xs" wrap="nowrap" justify="space-between">
        <Group gap="xs" wrap="nowrap" style={{ minWidth: 0 }}>
          {pin && <IconPin size={16} aria-hidden style={{ flexShrink: 0 }} />}
          <Text fw={500} style={{ minWidth: 0 }}>{guide.title}</Text>
        </Group>
        <Chevron size={16} aria-hidden style={{ flexShrink: 0 }} />
      </Group>
    </UnstyledButton>
  );
}

/**
 * What the drawer holds (spec §6), in the drawer crop of the help pictures (D37): What's new while unseen, the pinned guide while its screen
 * is open, This screen (D25), the search and All help; or one guide with Open full page. A screen without a guide says so and offers the
 * user's start card.
 */
export function HelpDrawerBody({ content, pathname, pinned, guideId, perms, onOpenGuide, onClose, unseen = false }: BodyProps) {
  const { t, i18n } = useTranslation();
  const read = useReadIds();
  const { base, device } = useHelpPlace();
  const tf: TFn = (key) => t(key);
  const dir = content.lang === 'ar' ? 'rtl' : 'ltr';
  const open = content.guides.find((g) => g.id === guideId);
  if (open) {
    const Back = i18n.dir() === 'rtl' ? IconArrowRight : IconArrowLeft;
    return (
      <Box data-help-crop="drawer">
        <Stack gap="md">
          <Group justify="space-between" wrap="nowrap">
            <Button variant="subtle" size="compact-sm" leftSection={<Back size={16} />} onClick={() => onOpenGuide(null)}>{t('common.back')}</Button>
            <Anchor component={Link} to={`${base}/${open.id}`} onClick={onClose} fz="sm">{t('help.openFullPage')}</Anchor>
          </Group>
          <Stack gap={4}>
            <Title order={3}>{open.title}</Title>
            <Text c="dimmed" fz="sm">{open.summary}</Text>
          </Stack>
          <GuideView guide={open} t={tf} dir={dir} on={device} />
        </Stack>
      </Box>
    );
  }
  const { pin, here } = drawerGuides(content.guides, pathname, pinned);
  const release = unseen ? content.whatsNew[0] : undefined;
  return (
    <Box data-help-crop="drawer">
      <Stack gap="md">
        {release && (
          <Paper withBorder radius="md" p="sm">
            <Anchor component={Link} to={`${base}/new`} onClick={onClose} fw={600}>{t('help.whatsNewIn', { version: release.version })}</Anchor>
            <Stack gap={2} mt={4}>
              {release.items.slice(0, 3).map((item, i) => <Text key={i} fz="sm">{item.title}</Text>)}
            </Stack>
          </Paper>
        )}
        {pin && <GuideRow guide={pin} pin onOpen={onOpenGuide} />}
        {here.length > 0 && (
          <Stack gap={4} data-help="help.drawer.this-screen">
            <Text fz="xs" fw={600} c="dimmed" tt="uppercase">{t('help.thisScreen')}</Text>
            {here.map((g) => <GuideRow key={g.id} guide={g} onOpen={onOpenGuide} />)}
          </Stack>
        )}
        {!pin && here.length === 0 && (
          <Stack gap="xs">
            <Text c="dimmed">{t('help.noGuide')}</Text>
            <StartCard role={suggestedPath(perms)} content={content} read={read} onClick={onClose} />
          </Stack>
        )}
        <Divider />
        <SearchBox content={content} onOpen={onOpenGuide} perms={perms} onLeave={onClose} />
        <Anchor component={Link} to={base} data-help="help.drawer.all" onClick={onClose} fw={500}>{t('help.allHelp')}</Anchor>
      </Stack>
    </Box>
  );
}

/**
 * The Drawer's props for the window. Always on the right: Mantine lays the drawer out with flexbox, which follows the page's dir="rtl", so
 * "right" is the end side in both languages, as PmPage's drawer is. On a desktop it sits beside the page without taking it over (no
 * overlay, no focus trap, the page scrolls and takes clicks), so someone can follow a guide on the screen it is about; moving focus in, Esc
 * and giving focus back are then the drawer's own (drawerPanel.ts), since Mantine's Esc listens on the whole window and would also take an
 * Esc meant for a field or a dialog on the page. On a phone-sized window it covers the whole width (Mantine's Drawer has no fullScreen) and stays
 * modal, with Mantine's own Esc and focus return.
 */
export function drawerProps(isPhone: boolean) {
  return isPhone
    ? { position: 'right', size: '100%' } as const
    : { position: 'right', size: 420, withOverlay: false, trapFocus: false, lockScroll: false, closeOnClickOutside: false, closeOnEscape: false } as const;
}

type ViewProps = {
  opened: boolean;
  onClose: () => void;
  isPhone: boolean;
  /** The help content could not load: the failure message with Close (`onFailedClose`) in place of the loader. */
  failed: boolean;
  onFailedClose: () => void;
  /** The drawer's body once the content is there; a loader until then. */
  children?: ReactNode;
  /** For tests without a DOM: rendered in place, with no portal and no transition. */
  inPlace?: boolean;
};

/**
 * The drawer around its body: the title, and the loader or the failure message while there is no content. Only shell words show here
 * (help.menuItem, help.loadFailed): the help words come with the content. `data-help-drawer` on its root is how focus inside the drawer is
 * told from focus on the page (HELP_DRAWER in shell/panel.ts). Beside the page, FocusOnOpen moves focus in each time it opens.
 */
export function HelpDrawerView({ opened, onClose, isPhone, failed, onFailedClose, children, inPlace = false }: ViewProps) {
  const { t } = useTranslation();
  return (
    <Drawer
      opened={opened} onClose={onClose} {...drawerProps(isPhone)} title={<Text fw={600}>{t('help.menuItem')}</Text>} data-help-drawer
      {...(inPlace ? { withinPortal: false, transitionProps: { duration: 0 } } : {})}
    >
      {!isPhone && <FocusOnOpen />}
      {failed && <LazyFailedInline message="help.loadFailed" onClose={onFailedClose} />}
      {children ?? (!failed && <Center py="xl"><Loader size="sm" /></Center>)}
    </Drawer>
  );
}

/** The "?" drawer (spec §6), with the help content of the app's language. */
export default function HelpDrawer() {
  const help = useHelp();
  const { pathname } = useLocation();
  const { me } = useAuth();
  const unseen = useHelpDot();
  const { data: content, isError } = useHelpContent();
  const retry = useRetryHelp();
  const perms = me?.permissions ?? null;
  useMarkRead(help.guideId);
  usePanelKeys({ opened: help.opened, panel: help.panel, close: help.close, opener: help.opener });
  return (
    // Close on a failure forgets it, so the help loads again (the content never goes stale, so nothing else would try).
    <HelpDrawerView opened={help.opened} onClose={help.close} isPhone={!help.panel} failed={isError} onFailedClose={() => { retry(); help.close(); }}>
      {content && (
        <HelpDrawerBody content={content} pathname={pathname} pinned={help.pinned} guideId={help.guideId} perms={perms} unseen={unseen}
          onOpenGuide={(id) => help.open(id ?? undefined)} onClose={help.close} />
      )}
    </HelpDrawerView>
  );
}
