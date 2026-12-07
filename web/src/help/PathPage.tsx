import { Group, Paper, Stack, Text, Title, UnstyledButton } from '@mantine/core';
import { IconCircle, IconCircleCheck } from '@tabler/icons-react';
import { useTranslation } from 'react-i18next';
import { Link, Navigate, useParams } from 'react-router';
import { PATH_ORDER } from './paths';
import { useReadIds } from './StartCard';
import type { Guide, HelpContent, PathRole } from './types';

/** /help/path/:role: a path's guides in their order (paths.json), each ticked once read in this browser. */
export default function PathPage({ content }: { content: HelpContent }) {
  const { t } = useTranslation();
  const { role = '' } = useParams();
  const read = useReadIds();
  if (!(PATH_ORDER as readonly string[]).includes(role)) return <Navigate to="/help" replace />;
  const r = role as PathRole;
  const guides = content.paths[r].map((id) => content.guides.find((g) => g.id === id)).filter((g): g is Guide => !!g);
  const done = guides.filter((g) => read.includes(g.id)).length;
  return (
    <Stack gap="md" maw={760}>
      <Stack gap={4}>
        <Title order={3}>{t(`help.path.${r}`)}</Title>
        <Text c="dimmed">{t(`help.purpose.${r}`)}</Text>
        <Text fz="sm" c="dimmed">{t('help.readCount', { read: done, total: guides.length })}</Text>
      </Stack>
      <Stack gap="xs">
        {guides.map((g, i) => {
          const tick = read.includes(g.id);
          const Mark = tick ? IconCircleCheck : IconCircle;
          return (
            <UnstyledButton key={g.id} component={Link} to={`/help/${g.id}`}>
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
