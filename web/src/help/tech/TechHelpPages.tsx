import { Anchor, Center, Group, Loader, Paper, Stack, Text, Title, UnstyledButton } from '@mantine/core';
import { IconChevronLeft } from '@tabler/icons-react';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate, useParams } from 'react-router';
import { useAuthOptional } from '@/auth/AuthContext';
import { LazyFailed } from '@/components/LazyBoundary';
import { useHelpContent } from '../content';
import GuidePage from '../GuidePage';
import { moduleGuides } from '../ModulePage';
import { PathGuides, pathGuides } from '../PathPage';
import { phonePaths } from '../paths';
import { HelpPlaceContext, PHONE } from '../place';
import { useReadIds } from '../reads';
import { SearchBox } from '../SearchBox';
import { plainHelpText, type TFn } from '../text';
import type { HelpContent } from '../types';
import { WhatsNewList } from '../WhatsNewList';

/**
 * /tech/help (spec §7): the search, the phone's paths with read ticks (the Technician path; the Store keeper path too, first for a store
 * keeper, both offline: phonePaths, D10), What's new in the newest release and the phone guides by module.
 */
export function TechHelpHome({ content, perms }: { content: HelpContent; perms: string[] | null }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const tf: TFn = (key) => t(key);
  const read = useReadIds();
  const release = content.whatsNew[0];
  const phone = content.guides.filter((g) => g.device === 'phone');
  // Modules in modules.json's order; a guide's module missing from it still gets its group, under its key.
  const keys = [...new Set([...content.modules.map((m) => m.key), ...phone.map((g) => g.module)])];
  const groups = keys
    .map((key) => ({ key, title: plainHelpText(content.modules.find((m) => m.key === key)?.title ?? key, tf), guides: moduleGuides(content, key).filter((g) => g.device === 'phone') }))
    .filter((m) => m.guides.length > 0);
  return (
    <Stack gap="xl">
      <SearchBox content={content} perms={perms} onOpen={(id) => navigate(`${PHONE.base}/${id}`)} />
      <Stack gap="xl" data-help="tech.help.paths">
        {phonePaths(perms).map((role) => <PathGuides key={role} role={role} guides={pathGuides(content, role)} read={read} order={4} />)}
      </Stack>
      {release && (
        <Stack gap="sm">
          <WhatsNewList releases={[release]} perms={perms} />
          <Anchor component={Link} to={`${PHONE.base}/new`} fz="sm">{t('help.allReleases')}</Anchor>
        </Stack>
      )}
      {groups.length > 0 && (
        <Stack gap="md">
          <Title order={4}>{t('help.modules')}</Title>
          {groups.map((m) => (
            <Stack key={m.key} gap="xs">
              <Text fw={600}>{m.title}</Text>
              {m.guides.map((g) => (
                <UnstyledButton key={g.id} component={Link} to={`${PHONE.base}/${g.id}`}>
                  <Paper withBorder radius="md" p="sm">
                    <Text fw={500}>{g.title}</Text>
                    <Text fz="sm" c="dimmed" lineClamp={1}>{g.summary}</Text>
                  </Paper>
                </UnstyledButton>
              ))}
            </Stack>
          ))}
        </Stack>
      )}
    </Stack>
  );
}

/**
 * The phone's help pages (D1), loaded on demand from TechApp.tsx: the help content in the app's language (in the precache, so also offline),
 * then the page asked for. The guide page and What's new are the desktop's, with the phone's place (links under /tech/help, Do it now for
 * the phone, full-width pictures). `me` is null offline: both phone paths then, and no permission is held against Do it now.
 */
export default function TechHelpPages({ page }: { page: 'home' | 'guide' | 'new' }) {
  const { t } = useTranslation();
  const { id } = useParams();
  const perms = useAuthOptional()?.me?.permissions ?? null;
  const { data: content, isError } = useHelpContent();
  return (
    <HelpPlaceContext.Provider value={PHONE}>
      <Stack gap="md">
        {page !== 'home' && (
          <Anchor component={Link} to={PHONE.base} fz="sm" style={{ alignSelf: 'flex-start' }}>
            <Group gap={2} wrap="nowrap"><IconChevronLeft size={14} className="mirror-rtl" />{t('help.menuItem')}</Group>
          </Anchor>
        )}
        {page === 'home' && <Title order={3}>{t('help.menuItem')}</Title>}
        {isError && <LazyFailed message="help.loadFailed" />}
        {!content && !isError && <Center py="xl"><Loader /></Center>}
        {content && page === 'home' && <TechHelpHome content={content} perms={perms} />}
        {/* A new guide starts in the app's language again. */}
        {content && page === 'guide' && <GuidePage key={id} content={content} />}
        {content && page === 'new' && <WhatsNewList releases={content.whatsNew.slice(0, 6)} perms={perms} />}
      </Stack>
    </HelpPlaceContext.Provider>
  );
}
