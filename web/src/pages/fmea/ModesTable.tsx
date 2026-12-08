import { Badge, Group, Table, Text, Tooltip } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import type { FailureModeRow, RpnBandName } from '@/api/types';
import { pick } from '@/components/bilingual';
import { fmtNumber } from '@/components/utils';
import { helpFirst } from '@/help/shell/anchor';
import { bandColor, bandOfName } from './fmea';

/** The RPN with its band colour. Always carries the tooltip that says what an RPN is. */
export function RpnChip({ rpn, band }: { rpn: number; band: RpnBandName }) {
  const { t } = useTranslation();
  return (
    <Tooltip label={t('fmea.rpnTip')} multiline w={260} withArrow>
      <Badge color={bandColor(bandOfName(band))} variant="filled" size="lg" aria-label={`${t('fmea.rpn')} ${rpn}, ${t(`fmea.band.${bandOfName(band)}`)}`}>{fmtNumber(rpn)}</Badge>
    </Tooltip>
  );
}

/** The "Severity 9+" flag: shown on any mode with severity 9 or more, whatever its band. */
export function SevereFlag() {
  const { t } = useTranslation();
  return <Badge color="red" variant="outline" size="sm">{t('fmea.severe')}</Badge>;
}

/** A category's failure modes, highest RPN first as the server sends them. A click (or Enter) on a row opens the editor. */
export function ModesTable({ rows, onOpen }: { rows: FailureModeRow[]; onOpen: (id: string) => void }) {
  const { t } = useTranslation();
  if (rows.length === 0) return <Text c="dimmed" py="md">{t('fmea.noModes')}</Text>;
  return (
    <Table.ScrollContainer minWidth={760}>
      <Table highlightOnHover verticalSpacing="xs">
        <Table.Thead>
          <Table.Tr>
            <Table.Th>{t('fmea.mode')}</Table.Th>
            <Table.Th ta="center" title={t('fmea.severityLabel')}>{t('fmea.s')}</Table.Th>
            <Table.Th ta="center" title={t('fmea.occurrenceLabel')}>{t('fmea.o')}</Table.Th>
            <Table.Th ta="center" title={t('fmea.detectionLabel')}>{t('fmea.d')}</Table.Th>
            <Table.Th ta="center"><Tooltip label={t('fmea.rpnTip')} multiline w={260} withArrow><span data-help="fmea.modes.rpn">{t('fmea.rpn')}</span></Tooltip></Table.Th>
            <Table.Th ta="end">{t('fmea.codes')}</Table.Th>
            <Table.Th ta="end">{t('fmea.breakdowns')}</Table.Th>
            <Table.Th ta="end">{t('fmea.tasksAdopted')}</Table.Th>
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {rows.map((r, ri) => (
            <Table.Tr key={r.id} {...helpFirst(ri, 'fmea.modes.first')} style={{ cursor: 'pointer', opacity: r.isActive ? 1 : 0.6 }} tabIndex={0} onClick={() => onOpen(r.id)}
              onKeyDown={(e) => { if (e.key === 'Enter') onOpen(r.id); }}>
              <Table.Td>
                <Group gap={6} wrap="wrap">
                  <Text fw={500}>{pick(r.name, r.nameAr)}</Text>
                  {r.severe && <SevereFlag />}
                  {!r.isActive && <Badge color="gray" variant="light" size="sm">{t('common.inactive')}</Badge>}
                </Group>
              </Table.Td>
              <Table.Td ta="center">{r.severity}</Table.Td>
              <Table.Td ta="center">{r.occurrence}</Table.Td>
              <Table.Td ta="center">{r.detection}</Table.Td>
              <Table.Td ta="center"><RpnChip rpn={r.rpn} band={r.band} /></Table.Td>
              <Table.Td ta="end">{fmtNumber(r.codes)}</Table.Td>
              <Table.Td ta="end">{fmtNumber(r.breakdowns)}</Table.Td>
              <Table.Td ta="end">{r.tasks === 0 ? '—' : `${r.tasksAdopted} / ${r.tasks}`}</Table.Td>
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
    </Table.ScrollContainer>
  );
}
