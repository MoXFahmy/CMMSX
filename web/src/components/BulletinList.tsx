import { useState } from 'react';
import { Anchor, Center, Divider, Group, Loader, Stack, Text, Tooltip } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { IconPinned } from '@tabler/icons-react';
import { get } from '@/api/client';
import { fmtDate } from '@/components/utils';
import { formatBody, type BulletinPost } from './bulletin';

/** Longer than this many characters (or lines) a post starts folded, with "Show more". */
const FOLD_AT = 220;

function Post({ post }: { post: BulletinPost }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);
  const long = post.body.length > FOLD_AT || post.body.split(/\r\n|\r|\n/).length > 4;
  const meta = [post.siteName, post.createdByName, fmtDate(post.startsAt)].filter(Boolean).join(' · ');
  return (
    <Stack gap={2}>
      <Group gap={6} wrap="nowrap" align="flex-start">
        {post.pinned && <Tooltip label={t('bulletin.pinned')}><IconPinned size={16} style={{ flexShrink: 0, marginTop: 3 }} aria-label={t('bulletin.pinned')} /></Tooltip>}
        <Text fw={600} fz="sm" dir="auto" style={{ minWidth: 0, overflowWrap: 'anywhere' }}>{post.title}</Text>
      </Group>
      {/* The text is escaped by formatBody: line breaks only, no links, no markup. */}
      <Text fz="sm" dir="auto" lineClamp={open || !long ? undefined : 4} style={{ overflowWrap: 'anywhere' }} dangerouslySetInnerHTML={{ __html: formatBody(post.body) }} />
      {long && <Anchor component="button" type="button" fz="xs" onClick={() => setOpen(!open)} style={{ alignSelf: 'flex-start' }}>{open ? t('bulletin.less') : t('bulletin.more')}</Anchor>}
      <Text fz="xs" c="var(--cmx-label)">{meta}</Text>
    </Stack>
  );
}

/**
 * The bulletin board's posts for the person looking (the server filters them: running now, their site, their role; pinned first, at most 20).
 * Used by the home card and, in Task 6, the dashboard widget; the frame and its title are the caller's.
 */
export function BulletinList() {
  const { t } = useTranslation();
  const { data, isLoading, isError } = useQuery({ queryKey: ['bulletin'], queryFn: () => get<BulletinPost[]>('/bulletin'), refetchInterval: 5 * 60_000 });
  if (isLoading) return <Center h={80}><Loader size="sm" /></Center>;
  if (isError) return <Text c="dimmed" fz="sm">{t('home.cardError')}</Text>;
  if (!data?.length) return <Text c="dimmed" fz="sm">{t('bulletin.empty')}</Text>;
  return (
    <Stack gap="sm">
      {data.map((p, i) => (
        <Stack key={p.id} gap="sm">
          {i > 0 && <Divider />}
          <Post post={p} />
        </Stack>
      ))}
    </Stack>
  );
}
