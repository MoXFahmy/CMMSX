import { Anchor, Box, Button, Center, Divider, Drawer, Group, Loader, Paper, Stack, Text, Title, UnstyledButton } from '@mantine/core';
import { useMediaQuery } from '@mantine/hooks';
import { IconArrowLeft, IconArrowRight, IconChevronLeft, IconChevronRight, IconPin } from '@tabler/icons-react';
import { useEffect } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useLocation } from 'react-router';
import { useAuth } from '@/auth/AuthContext';
import { LazyFailedInline } from '@/components/LazyBoundary';
import { useHelpContent } from './content';
import { GuideView } from './GuideView';
import { suggestedPath } from './paths';
import { guidesForPath, routeMatches } from './screenGuides';
import { SearchBox } from './SearchBox';
import { useHelp } from './shell/HelpProvider';
import { markRead } from './shell/seen';
import { useHelpDot } from './shell/useHelpDot';
import { StartCard, useReadIds } from './StartCard';
import type { TFn } from './text';
import type { Guide, HelpContent } from './types';

type BodyProps = {
  content: HelpContent;
  pathname: string;
  /** The last guide opened (kept on top while one of its routes matches `pathname`). */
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
            <Anchor component={Link} to={`/help/${open.id}`} onClick={onClose} fz="sm">{t('help.openFullPage')}</Anchor>
          </Group>
          <Stack gap={4}>
            <Title order={3}>{open.title}</Title>
            <Text c="dimmed" fz="sm">{open.summary}</Text>
          </Stack>
          <GuideView guide={open} t={tf} dir={dir} />
        </Stack>
      </Box>
    );
  }
  const pin = pinned ? content.guides.find((g) => g.id === pinned && routeMatches(g, pathname)) : undefined;
  const here = guidesForPath(content.guides, pathname).filter((g) => g.id !== pin?.id);
  const release = unseen ? content.whatsNew[0] : undefined;
  return (
    <Box data-help-crop="drawer">
      <Stack gap="md">
        {release && (
          <Paper withBorder radius="md" p="sm">
            <Anchor component={Link} to="/help/new" onClick={onClose} fw={600}>{t('help.whatsNewIn', { version: release.version })}</Anchor>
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
        <Anchor component={Link} to="/help" data-help="help.drawer.all" onClick={onClose} fw={500}>{t('help.allHelp')}</Anchor>
      </Stack>
    </Box>
  );
}

/** The "?" drawer (spec §6): on the end side of the screen (the left in Arabic), the whole width of a phone-sized window
 * (Mantine's Drawer has no fullScreen); Esc closes it. */
export default function HelpDrawer() {
  const { t, i18n } = useTranslation();
  const help = useHelp();
  const { pathname } = useLocation();
  const { me } = useAuth();
  const unseen = useHelpDot();
  const isPhone = useMediaQuery('(max-width: 48em)') ?? false;
  const { data: content, isError } = useHelpContent();
  const perms = me?.permissions ?? null;
  const { guideId } = help;
  useEffect(() => {
    if (!guideId) return;
    try {
      markRead(guideId, window.localStorage);
    } catch { /* no localStorage */ }
  }, [guideId]);
  return (
    <Drawer
      opened={help.opened} onClose={help.close} position={i18n.dir() === 'rtl' ? 'left' : 'right'}
      size={isPhone ? '100%' : 420}
      title={<Text fw={600}>{t('help.title')}</Text>}
    >
      {isError && <LazyFailedInline message="help.loadFailed" onClose={help.close} />}
      {content
        ? <HelpDrawerBody content={content} pathname={pathname} pinned={help.pinned} guideId={guideId} perms={perms} unseen={unseen}
          onOpenGuide={(id) => help.open(id ?? undefined)} onClose={help.close} />
        : !isError && <Center py="xl"><Loader size="sm" /></Center>}
    </Drawer>
  );
}
