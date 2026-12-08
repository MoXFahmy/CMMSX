import { useState } from 'react';
import { Card, Stack, Text, TextInput } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import { IconSearch } from '@tabler/icons-react';
import { findPart, searchParts } from './stock';
import { useTech } from './useTech';
import type { StockPart } from './types';
import { helpFirst } from '@/help/shell/anchor';

/** Search the phone's copy of parts (also typed or scanned codes). */
export function PartSearch({ onPick, autoFocus }: { onPick: (p: StockPart) => void; autoFocus?: boolean }) {
  const { t } = useTranslation();
  const { stock } = useTech();
  const [text, setText] = useState('');
  const exact = findPart(stock, text);
  const found = exact ? [exact] : searchParts(stock, text);
  return (
    <Stack gap="xs">
      <TextInput data-help="tech.part-search.input" leftSection={<IconSearch size={16} />} placeholder={t('techStock.searchParts')} value={text} onChange={(e) => setText(e.currentTarget.value)} data-autofocus={autoFocus} />
      {!stock && <Text fz="sm" c="dimmed">{t('techStock.noCopy')}</Text>}
      {text.trim() && found.length === 0 && stock && <Text fz="sm" c="dimmed">{t('techStock.noMatch')}</Text>}
      {found.map((p, n) => (
        <Card key={p.id} {...helpFirst(n, 'tech.part-search.first')} withBorder p="xs" onClick={() => onPick(p)} style={{ cursor: 'pointer' }}>
          <Text fz="sm" fw={600}>{p.partNumber}</Text><Text fz="xs" c="dimmed">{p.name}</Text>
        </Card>
      ))}
    </Stack>
  );
}
