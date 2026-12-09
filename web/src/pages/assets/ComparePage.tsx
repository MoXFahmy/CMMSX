import { useState } from 'react';
import { Alert, Anchor, Badge, Button, Card, Group, Image, Loader, ScrollArea, Switch, Table, Text } from '@mantine/core';
import { useQueries, useQuery } from '@tanstack/react-query';
import { Link, useSearchParams } from 'react-router';
import { useTranslation } from 'react-i18next';
import { IconArrowLeft } from '@tabler/icons-react';
import { get } from '@/api/client';
import type { AssetDetail, CustomField } from '@/api/types';
import { useAuth } from '@/auth/AuthContext';
import { PageHeader } from '@/components/PageHeader';
import { CodeText } from '@/components/CodeText';
import { formatRating } from '@/components/specs';
import { fmtDate } from '@/components/utils';
import { canCompare, compareRows, COMPARE_MAX, COMPARE_MIN, type CompareRow } from './compare';

/** The ids in the address, one of each, in order. */
const idsOf = (raw: string | null) => [...new Set((raw ?? '').split(',').map((s) => s.trim()).filter(Boolean))];

/**
 * Compare (0.32.0, web only): two to six assets of one category side by side: brand, model, serial number, each specification with its
 * unit, "Also on the plate" and the nameplate photo. Rows that differ are marked and "Show differences only" hides the rest.
 */
export function ComparePage() {
  const { t } = useTranslation();
  const { terms } = useAuth();
  const [params] = useSearchParams();
  const ids = idsOf(params.get('ids'));
  const [onlyDiffs, setOnlyDiffs] = useState(false);
  const countOk = ids.length >= COMPARE_MIN && ids.length <= COMPARE_MAX;

  const results = useQueries({ queries: ids.slice(0, COMPARE_MAX + 1).map((id) => ({ queryKey: ['asset', id], queryFn: () => get<AssetDetail>(`/assets/${id}`), enabled: countOk })) });
  const { data: fields, isLoading: fieldsLoading, error: fieldsError } = useQuery({ queryKey: ['custom-fields', 'Asset'], queryFn: () => get<CustomField[]>('/custom-fields', { entityType: 'Asset' }), enabled: countOk });

  const loading = countOk && (results.some((r) => r.isLoading) || fieldsLoading);
  const failed = results.find((r) => r.error)?.error ?? fieldsError;
  const assets = results.map((r) => r.data).filter((a): a is AssetDetail => !!a);
  const verdict = countOk && !loading && !failed ? canCompare(assets) : null;

  const header = <PageHeader title={t('compare.title')} subtitle={t('compare.subtitle', { min: COMPARE_MIN, max: COMPARE_MAX })} crumbs={[{ label: terms.assets, to: '/assets' }, { label: t('compare.title') }]}
    actions={<Button component={Link} to="/assets" variant="default" leftSection={<IconArrowLeft size={16} />}>{t('compare.back')}</Button>} />;

  if (!countOk) return <>{header}<Alert color="orange" data-compare="count">{t(ids.length < COMPARE_MIN ? 'assets.compareNo.few' : 'assets.compareNo.many', { max: COMPARE_MAX })}</Alert></>;
  if (loading) return <>{header}<Loader /></>;
  if (failed) return <>{header}<Alert color="red">{(failed as Error).message}</Alert></>;
  if (verdict && !verdict.ok) return <>{header}<Alert color="orange" data-compare={verdict.reason}>{t(`assets.compareNo.${verdict.reason}`, { max: COMPARE_MAX })}</Alert></>;

  const rows = compareRows(assets, fields ?? []);
  const shown = onlyDiffs ? rows.filter((r) => r.differs) : rows;
  const label = (r: CompareRow) => (r.key === 'brand' || r.key === 'model' || r.key === 'serial' || r.key === 'also' ? t(LABELS[r.key]) : r.label);
  const value = (r: CompareRow, v: string | null): string => {
    if (v == null) return '—';
    if (r.rating) return formatRating(v, r.unit);
    if (r.type === 'Boolean') return v === 'true' ? t('common.yes') : v === 'false' ? t('common.no') : v;
    if (r.type === 'Date') return fmtDate(v);
    return v;
  };

  return (
    <>
      {header}
      <Card p="sm">
        <Group justify="space-between" mb="sm">
          <Switch data-help="asset.compare.only-differences" label={t('compare.onlyDifferences')} checked={onlyDiffs} onChange={(e) => setOnlyDiffs(e.currentTarget.checked)} />
          {onlyDiffs && shown.length === 0 && <Text fz="sm" c="dimmed">{t('compare.nothingDiffers')}</Text>}
        </Group>
        <ScrollArea>
          <Table data-help="asset.compare.table" withTableBorder withColumnBorders verticalSpacing="xs" miw={Math.max(480, 180 + assets.length * 190)}>
            <Table.Thead>
              <Table.Tr>
                <Table.Th w={180} />
                {assets.map((a) => (
                  <Table.Th key={a.id} miw={170}>
                    <Anchor component={Link} to={`/assets/${a.id}`} fw={600} fz="sm"><CodeText>{a.assetNumber}</CodeText></Anchor>
                    <Text fz="xs" c="dimmed" fw={400}>{a.name}</Text>
                  </Table.Th>
                ))}
              </Table.Tr>
            </Table.Thead>
            <Table.Tbody>
              {shown.map((r) => (
                <Table.Tr key={r.key} data-row={r.key} data-differs={r.differs ? 'true' : 'false'} bg={r.differs ? 'var(--mantine-color-yellow-light)' : undefined}>
                  <Table.Td fw={600} fz="sm">
                    <Group gap={6} wrap="nowrap">{label(r)}{r.differs && <Badge size="xs" color="yellow" variant="light">{t('compare.differs')}</Badge>}</Group>
                  </Table.Td>
                  {r.values.map((v, i) => <Table.Td key={assets[i].id} fz="sm" style={{ wordBreak: 'break-word' }}><bdi>{value(r, v)}</bdi></Table.Td>)}
                </Table.Tr>
              ))}
              <Table.Tr data-row="photo">
                <Table.Td fw={600} fz="sm">{t('assets.nameplatePhoto')}</Table.Td>
                {assets.map((a) => (
                  <Table.Td key={a.id}>
                    {a.nameplatePhotoId ? (
                      <Anchor href={`/api/attachments/${a.nameplatePhotoId}/content`} target="_blank" rel="noreferrer">
                        <Image src={`/api/attachments/${a.nameplatePhotoId}/content`} h={90} w="auto" fit="contain" radius="sm" alt={t('assets.nameplatePhoto')} />
                      </Anchor>
                    ) : <Text fz="sm">—</Text>}
                  </Table.Td>
                ))}
              </Table.Tr>
            </Table.Tbody>
          </Table>
        </ScrollArea>
      </Card>
    </>
  );
}

const LABELS = { brand: 'assets.manufacturer', model: 'assets.model', serial: 'assets.serialNumber', also: 'nameplate.alsoOnPlate' } as const;
