import { Anchor, Paper, Stack, Text, Title } from '@mantine/core';
import { useEffect } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { suggestedPath } from './paths';
import { useHelpPlace } from './place';
import { markSeen, SEEN_EVENT } from './shell/seen';
import type { WhatsNewRelease } from './types';

/**
 * What's new (spec §8): the releases given, newest first, each with the items for the user's own role first. Showing it marks the newest
 * release as seen (the dot goes, in every tab and in the menu, through the `cmx-help-seen` event).
 */
export function WhatsNewList({ releases, perms }: { releases: WhatsNewRelease[]; perms: string[] | null }) {
  const { t } = useTranslation();
  const role = suggestedPath(perms);
  const { base } = useHelpPlace();
  const newest = releases[0]?.version ?? '';
  useEffect(() => {
    if (!newest) return;
    try {
      markSeen(newest, window.localStorage);
      window.dispatchEvent(new Event(SEEN_EVENT));
    } catch { /* no localStorage: the dot stays */ }
  }, [newest]);
  return (
    <Stack gap="md">
      {releases.map((r) => {
        const items = [...r.items].sort((a, b) => Number(!a.roles.includes(role)) - Number(!b.roles.includes(role)));
        return (
          <Paper key={r.version} withBorder radius="md" p="md">
            <Title order={4}>{t('help.whatsNewIn', { version: r.version })}</Title>
            <Text fz="xs" c="dimmed" mb="sm">{r.date}</Text>
            <Stack gap="sm">
              {items.map((item, i) => (
                <Stack key={i} gap={2}>
                  {item.guide
                    ? <Anchor component={Link} to={`${base}/${item.guide}`} fw={600}>{item.title}</Anchor>
                    : <Text fw={600}>{item.title}</Text>}
                  <Text fz="sm">{item.text}</Text>
                </Stack>
              ))}
            </Stack>
          </Paper>
        );
      })}
    </Stack>
  );
}
