import { Group, Stack, Text, TextInput, UnstyledButton } from '@mantine/core';
import { useDebouncedValue } from '@mantine/hooks';
import { IconDeviceDesktop, IconDeviceMobile, IconSearch } from '@tabler/icons-react';
import { useCallback, useMemo, useState, type KeyboardEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { suggestedPath } from './paths';
import { buildIndex, timedSearch, type Hit } from './search';
import { useReadIds } from './reads';
import { StartCard } from './StartCard';
import { plainHelpText, type TFn } from './text';
import type { Guide, HelpContent } from './types';

function HitRow({ hit, guide, module, onOpen }: { hit: Hit; guide: Guide; module: string; onOpen: (id: string) => void }) {
  const DeviceIcon = guide.device === 'phone' ? IconDeviceMobile : IconDeviceDesktop;
  return (
    <UnstyledButton onClick={() => onOpen(hit.id)} p="xs" style={{ borderRadius: 8 }}>
      <Group gap="xs" wrap="nowrap" align="flex-start">
        <DeviceIcon size={16} style={{ flexShrink: 0, marginTop: 3 }} aria-hidden />
        <Stack gap={2} style={{ minWidth: 0 }}>
          <Text fw={500}>{guide.title}</Text>
          <Text fz="sm" c="dimmed" lineClamp={2}>{hit.snippet.map((s, i) => (s.match ? <strong key={i}>{s.text}</strong> : s.text))}</Text>
          <Text fz="xs" c="dimmed">{module}</Text>
        </Stack>
      </Group>
    </UnstyledButton>
  );
}

/**
 * The help search (spec §7): 120 ms after the last key, the whole-word matches and then the partial ones (D35), each with its device, the
 * words that matched in bold and its module. Enter opens the first result. Nothing found says so and offers the user's start card.
 */
export function SearchBox({ content, onOpen, perms, autoFocus, onLeave }: {
  content: HelpContent; onOpen: (id: string) => void; perms: string[] | null; autoFocus?: boolean; onLeave?: () => void;
}) {
  const { t } = useTranslation();
  const tf = useCallback<TFn>((key) => t(key), [t]);
  const read = useReadIds();
  const [q, setQ] = useState('');
  const [debounced] = useDebouncedValue(q, 120);
  const index = useMemo(() => buildIndex(content, tf), [content, tf]);
  const results = useMemo(() => (debounced.trim() ? timedSearch(index, debounced) : null), [index, debounced]);
  const guides = useMemo(() => new Map(content.guides.map((g) => [g.id, g])), [content]);
  const moduleTitle = (key: string) => { const m = content.modules.find((x) => x.key === key); return m ? plainHelpText(m.title, tf) : key; };
  const row = (hit: Hit) => {
    const guide = guides.get(hit.id);
    return guide ? <HitRow key={hit.id} hit={hit} guide={guide} module={moduleTitle(guide.module)} onOpen={onOpen} /> : null;
  };
  const onKeyDown = (e: KeyboardEvent<HTMLInputElement>) => {
    if (e.key !== 'Enter' || !q.trim()) return;
    const r = timedSearch(index, q); // now, not 120 ms later
    const first = r.full[0] ?? r.partial[0];
    if (first) onOpen(first.id);
  };
  const none = results !== null && results.full.length === 0 && results.partial.length === 0;
  return (
    <Stack gap="xs">
      <TextInput
        data-help="help.search" aria-label={t('help.search')} placeholder={t('help.search')} leftSection={<IconSearch size={16} />}
        value={q} onChange={(e) => setQ(e.currentTarget.value)} onKeyDown={onKeyDown} autoFocus={autoFocus} type="search"
      />
      {results && results.full.length > 0 && <Stack gap={2}>{results.full.map(row)}</Stack>}
      {results && results.partial.length > 0 && (
        <Stack gap={2}>
          <Text fz="xs" fw={600} c="dimmed" tt="uppercase">{t('help.partial')}</Text>
          {results.partial.map(row)}
        </Stack>
      )}
      {none && (
        <Stack gap="xs">
          <Text fz="sm" c="dimmed">{t('help.noResults')}</Text>
          <StartCard role={suggestedPath(perms)} content={content} read={read} onClick={onLeave} />
        </Stack>
      )}
    </Stack>
  );
}
