import { ActionIcon, Checkbox, Group, Menu, Tooltip } from '@mantine/core';
import { IconArrowDown, IconArrowUp, IconColumns3, IconRestore } from '@tabler/icons-react';
import { useTranslation } from 'react-i18next';
import { notifyError } from '@/components/utils';
import { arrangeColumns, columnsToSave, moveColumn } from './savedReports';

/**
 * Which columns of a report show and in what order (0.36.0): ticks in the report's order, with move up and move down. The choice is
 * <paramref name="chosen"/> (the view keeps it in its address), null for every column; saving a report keeps it.
 */
export function ReportColumnPicker({ columns, chosen, onChange }: { columns: { key: string; label: string }[]; chosen: string[] | null; onChange: (columns: string[] | null) => void }) {
  const { t } = useTranslation();
  const reportKeys = columns.map((c) => c.key);
  const { order, picked } = arrangeColumns(reportKeys, chosen);
  const label = (k: string) => columns.find((c) => c.key === k)?.label ?? k;
  const change = (nextOrder: string[], nextPicked: string[]) => onChange(columnsToSave(nextOrder, nextPicked, reportKeys));
  const toggle = (k: string) => {
    if (picked.includes(k) && picked.length === 1) { notifyError(new Error(t('rep.columns.atLeastOne'))); return; }
    change(order, picked.includes(k) ? picked.filter((x) => x !== k) : [...picked, k]);
  };
  const move = (k: string, by: -1 | 1) => change(moveColumn(order, picked, k, by), picked);
  return (
    <Menu closeOnItemClick={false} position="bottom-end">
      <Menu.Target>
        <Tooltip label={t('list.columns')}><ActionIcon variant="default" size="lg" aria-label={t('list.columns')}><IconColumns3 size={16} /></ActionIcon></Tooltip>
      </Menu.Target>
      <Menu.Dropdown mah={420} style={{ overflowY: 'auto' }}>
        {order.map((k) => {
          const on = picked.includes(k);
          const ticked = order.filter((x) => picked.includes(x));
          return (
            <Group key={k} gap={4} wrap="nowrap" justify="space-between" px="xs" py={4}>
              <Checkbox size="xs" label={label(k)} checked={on} onChange={() => toggle(k)} styles={{ input: { cursor: 'pointer' } }} />
              <Group gap={2} wrap="nowrap">
                <ActionIcon variant="subtle" size="sm" aria-label={t('rep.columns.up')} disabled={!on || ticked[0] === k} onClick={() => move(k, -1)}><IconArrowUp size={14} /></ActionIcon>
                <ActionIcon variant="subtle" size="sm" aria-label={t('rep.columns.down')} disabled={!on || ticked[ticked.length - 1] === k} onClick={() => move(k, 1)}><IconArrowDown size={14} /></ActionIcon>
              </Group>
            </Group>
          );
        })}
        {chosen && <><Menu.Divider /><Menu.Item leftSection={<IconRestore size={14} />} onClick={() => onChange(null)}>{t('list.resetColumns')}</Menu.Item></>}
      </Menu.Dropdown>
    </Menu>
  );
}
