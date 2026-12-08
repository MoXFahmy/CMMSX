import { Group, Paper, Stack, Text, ThemeIcon, UnstyledButton } from '@mantine/core';
import { IconCalendarWeek, IconPackage, IconSettings, IconTool, type TablerIcon } from '@tabler/icons-react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { useHelpPlace } from './place';
import type { HelpContent, PathRole } from './types';

const PATH_ICONS: Record<PathRole, TablerIcon> = { technician: IconTool, engineer: IconCalendarWeek, storekeeper: IconPackage, admin: IconSettings };

/** A path's start card: its icon, name, purpose and "{{read}} of {{total}} read"; it opens /help/path/<role> (on the phone /tech/help, which lists its paths). */
export function StartCard({ role, content, read, onClick }: { role: PathRole; content: HelpContent; read: string[]; onClick?: () => void }) {
  const { t } = useTranslation();
  const Icon = PATH_ICONS[role];
  const { base, device } = useHelpPlace();
  const ids = content.paths[role];
  const done = ids.filter((id) => read.includes(id)).length;
  return (
    <UnstyledButton component={Link} to={device === 'phone' ? base : `${base}/path/${role}`} onClick={onClick} style={{ display: 'block', height: '100%' }}>
      <Paper withBorder radius="md" p="md" h="100%">
        <Group gap="sm" wrap="nowrap" align="flex-start">
          <ThemeIcon variant="light" radius="md" size="lg"><Icon size={20} /></ThemeIcon>
          <Stack gap={4} style={{ minWidth: 0 }}>
            <Text fw={600}>{t(`help.path.${role}`)}</Text>
            <Text fz="sm" c="dimmed">{t(`help.purpose.${role}`)}</Text>
            <Text fz="xs" c="dimmed">{t('help.readCount', { read: done, total: ids.length })}</Text>
          </Stack>
        </Group>
      </Paper>
    </UnstyledButton>
  );
}
