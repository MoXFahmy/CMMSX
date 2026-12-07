import { Badge, Group, Paper, Stack, Text, ThemeIcon, Title, UnstyledButton } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import { Link, Navigate, useParams } from 'react-router';
import { moduleIcon } from './moduleIcons';
import { PATH_ORDER } from './paths';
import type { Guide, HelpContent } from './types';

const byId = (a: Guide, b: Guide) => (a.id < b.id ? -1 : a.id > b.id ? 1 : 0);

/** A module's guides in reading order: learn guides first, then tasks in the paths' order (paths.json), then the rest, each by id. */
function moduleGuides(content: HelpContent, key: string): Guide[] {
  const guides = content.guides.filter((g) => g.module === key);
  const order = PATH_ORDER.flatMap((r) => content.paths[r]);
  const at = (g: Guide) => order.indexOf(g.id);
  const learn = guides.filter((g) => g.kind === 'learn').sort(byId);
  const tasks = guides.filter((g) => g.kind === 'task' && at(g) >= 0).sort((a, b) => at(a) - at(b));
  const rest = guides.filter((g) => !learn.includes(g) && !tasks.includes(g)).sort(byId);
  return [...learn, ...tasks, ...rest];
}

/** /help/module/:module: the module's text and its guides. */
export default function ModulePage({ content }: { content: HelpContent }) {
  const { t } = useTranslation();
  const { module: key = '' } = useParams();
  const mod = content.modules.find((m) => m.key === key);
  if (!mod) return <Navigate to="/help" replace />;
  const Icon = moduleIcon(mod.icon);
  return (
    <Stack gap="md" maw={760}>
      <Group gap="sm" wrap="nowrap" align="flex-start">
        <ThemeIcon variant="light" radius="md" size="lg"><Icon size={20} /></ThemeIcon>
        <Stack gap={4}>
          <Title order={3}>{mod.title}</Title>
          <Text c="dimmed">{mod.text}</Text>
        </Stack>
      </Group>
      <Stack gap="xs">
        {moduleGuides(content, key).map((g) => (
          <UnstyledButton key={g.id} component={Link} to={`/help/${g.id}`}>
            <Paper withBorder radius="md" p="sm">
              <Group justify="space-between" wrap="nowrap" gap="sm">
                <Stack gap={0} style={{ minWidth: 0 }}>
                  <Text fw={500}>{g.title}</Text>
                  <Text fz="sm" c="dimmed" lineClamp={1}>{g.summary}</Text>
                </Stack>
                <Badge variant="light" color="gray" style={{ flexShrink: 0 }}>{t(`help.kind.${g.kind}`)}</Badge>
              </Group>
            </Paper>
          </UnstyledButton>
        ))}
      </Stack>
    </Stack>
  );
}
