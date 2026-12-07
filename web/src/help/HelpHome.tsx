import { Anchor, Badge, Group, Paper, SimpleGrid, Stack, Text, ThemeIcon, Title, UnstyledButton } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate } from 'react-router';
import { useAuth } from '@/auth/AuthContext';
import { moduleIcon, moduleOpen } from './moduleIcons';
import { startOrder } from './paths';
import { SearchBox } from './SearchBox';
import { useReadIds } from './reads';
import { StartCard } from './StartCard';
import { plainHelpText, type TFn } from './text';
import { WhatsNewList } from './WhatsNewList';
import type { HelpContent } from './types';

/**
 * /help (spec §4): the search, the four start cards (the user's first), What's new in the newest release (the user's items first) and the
 * modules, each with its menu icon, two lines, its guide count and "Not in your role" when the user cannot open it.
 */
export default function HelpHome({ content }: { content: HelpContent }) {
  const { t } = useTranslation();
  const { me } = useAuth();
  const navigate = useNavigate();
  const read = useReadIds();
  const tf: TFn = (key) => t(key);
  const perms = me?.permissions ?? null;
  const release = content.whatsNew[0];
  return (
    <Stack gap="xl">
      <SearchBox content={content} perms={perms} autoFocus onOpen={(id) => navigate(`/help/${id}`)} />
      <Stack gap="sm" data-help="help.start-cards">
        <Title order={3}>{t('help.startHere')}</Title>
        <SimpleGrid cols={{ base: 1, sm: 2, lg: 4 }} spacing="sm">
          {startOrder(perms).map((role) => <StartCard key={role} role={role} content={content} read={read} />)}
        </SimpleGrid>
      </Stack>
      {release && (
        <Stack gap="sm" data-help="help.whats-new">
          <WhatsNewList releases={[release]} perms={perms} />
          <Anchor component={Link} to="/help/new" fz="sm">{t('help.allReleases')}</Anchor>
        </Stack>
      )}
      <Stack gap="sm" data-help="help.modules">
        <Title order={3}>{t('help.modules')}</Title>
        <SimpleGrid cols={{ base: 1, sm: 2, lg: 3 }} spacing="sm">
          {content.modules.map((m) => {
            const Icon = moduleIcon(m.icon);
            const count = content.guides.filter((g) => g.module === m.key).length;
            return (
              <UnstyledButton key={m.key} component={Link} to={`/help/module/${m.key}`} style={{ display: 'block', height: '100%' }}>
                <Paper withBorder radius="md" p="md" h="100%">
                  <Group gap="sm" wrap="nowrap" align="flex-start">
                    <ThemeIcon variant="light" radius="md" size="lg"><Icon size={20} /></ThemeIcon>
                    <Stack gap={4} style={{ minWidth: 0 }}>
                      <Text fw={600}>{plainHelpText(m.title, tf)}</Text>
                      <Text fz="sm" c="dimmed" lineClamp={2}>{m.text}</Text>
                      <Group gap="xs">
                        <Text fz="xs" c="dimmed">{t('help.guides', { count })}</Text>
                        {!moduleOpen(m, perms) && <Badge size="xs" variant="light" color="gray">{t('help.notInRole')}</Badge>}
                      </Group>
                    </Stack>
                  </Group>
                </Paper>
              </UnstyledButton>
            );
          })}
        </SimpleGrid>
      </Stack>
    </Stack>
  );
}
