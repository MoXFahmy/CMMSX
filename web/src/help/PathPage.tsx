import { Group, Paper, Stack, Text, Title, UnstyledButton } from '@mantine/core';
import { IconCircle, IconCircleCheck } from '@tabler/icons-react';
import { useTranslation } from 'react-i18next';
import { Link, Navigate, useParams } from 'react-router';
import { PATH_ORDER } from './paths';
import { useHelpPlace } from './place';
import { useReadIds } from './reads';
import type { Guide, HelpContent, PathRole } from './types';

/** A path's guides in their order (paths.json); unknown ids are left out. */
export const pathGuides = (content: HelpContent, role: PathRole): Guide[] =>
  content.paths[role].map((id) => content.guides.find((g) => g.id === id)).filter((g): g is Guide => !!g);

/**
 * A path: its name, purpose and "{{read}} of {{total}} read", then its guides in order, each ticked once read in this browser. Shared by
 * /help/path/:role and the phone's /tech/help, whose place the guide links follow.
 */
export function PathGuides({ role, guides, read, order = 3 }: { role: PathRole; guides: Guide[]; read: string[]; order?: 3 | 4 }) {
  const { t } = useTranslation();
  const { base } = useHelpPlace();
  const done = guides.filter((g) => read.includes(g.id)).length;
  return (
    <Stack gap="md">
      <Stack gap={4}>
        <Title order={order}>{t(`help.path.${role}`)}</Title>
        <Text c="dimmed">{t(`help.purpose.${role}`)}</Text>
        <Text fz="sm" c="dimmed">{t('help.readCount', { read: done, total: guides.length })}</Text>
      </Stack>
      <Stack gap="xs">
        {guides.map((g, i) => {
          const tick = read.includes(g.id);
          const Mark = tick ? IconCircleCheck : IconCircle;
          return (
            <UnstyledButton key={g.id} component={Link} to={`${base}/${g.id}`}>
              <Paper withBorder radius="md" p="sm">
                <Group gap="sm" wrap="nowrap">
                  <Mark size={20} color={tick ? 'var(--mantine-color-teal-6)' : 'var(--mantine-color-dimmed)'} aria-hidden style={{ flexShrink: 0 }} />
                  <Stack gap={0} style={{ minWidth: 0 }}>
                    <Text fw={500}>{i + 1}. {g.title}</Text>
                    <Text fz="sm" c="dimmed" lineClamp={1}>{g.summary}</Text>
                  </Stack>
                </Group>
              </Paper>
            </UnstyledButton>
          );
        })}
      </Stack>
    </Stack>
  );
}

/** /help/path/:role: one path's guides. */
export default function PathPage({ content }: { content: HelpContent }) {
  const { role = '' } = useParams();
  const read = useReadIds();
  if (!(PATH_ORDER as readonly string[]).includes(role)) return <Navigate to="/help" replace />;
  const r = role as PathRole;
  return <Stack maw={760}><PathGuides role={r} guides={pathGuides(content, r)} read={read} /></Stack>;
}
