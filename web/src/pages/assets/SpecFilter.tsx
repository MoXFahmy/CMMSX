import { useEffect, useRef, useState } from 'react';
import { ActionIcon, Badge, Button, Group, MultiSelect, Popover, Select, Stack, Text, TextInput, Tooltip } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import { IconPlus, IconTrash, IconAdjustmentsHorizontal } from '@tabler/icons-react';
import type { CustomField } from '@/api/types';
import { pick } from '@/components/bilingual';
import { choiceUsable, rangeOk, rowsFromAddress, SPEC_MAX_ROWS, specParams, type SpecFilterTerm } from './specFilter';

type Row = { id: number; key: string; kind: SpecFilterTerm['kind']; from: string; to: string; values: string[]; text: string };

/** The fields a person can filter on for a category: specifications of a type the server filters (Number, Select, Text) that apply to it. */
export function filterFields(fields: CustomField[], categoryId: string | null): CustomField[] {
  if (!categoryId) return [];
  return fields.filter((f) => f.isSpecification && ['Number', 'Select', 'Text'].includes(f.dataType) && (f.categoryIds.length === 0 || f.categoryIds.includes(categoryId)));
}

const kindOf = (f: CustomField): Row['kind'] => (f.dataType === 'Number' ? 'range' : f.dataType === 'Select' ? 'choice' : 'contains');

let nextId = 1;
const blank = (key: string, kind: Row['kind']): Row => ({ id: nextId++, key, kind, from: '', to: '', values: [], text: '' });

function toRow(term: SpecFilterTerm): Row {
  const r = blank(term.key, term.kind);
  if (term.kind === 'range') { r.from = term.from; r.to = term.to; } else if (term.kind === 'choice') r.values = term.values; else r.text = term.text;
  return r;
}
const toTerm = (r: Row): SpecFilterTerm =>
  r.kind === 'range' ? { key: r.key, kind: 'range', from: r.from, to: r.to } : r.kind === 'choice' ? { key: r.key, kind: 'choice', values: r.values } : { key: r.key, kind: 'contains', text: r.text };
const fromParams = (values: string[], keys: string[] | null): Row[] => rowsFromAddress(values, keys).map(toRow);

type Props = {
  fields: CustomField[]; categoryId: string | null;
  /** The `spec` values in the address, and a way to replace them all. */
  values: string[]; onChange: (values: string[]) => void;
};

/**
 * The rating filter of the asset list (0.32.0): up to four rows, each a specification of the chosen category with from/to (Number, in the
 * field's unit), a multi-select (Select) or "contains" (Text). It writes repeated `spec` values and only ever valid ones. Needs a category.
 */
export function SpecFilter({ fields, categoryId, values, onChange }: Props) {
  const { t } = useTranslation();
  const options = filterFields(fields, categoryId);
  // Until the fields are known nothing is dropped from the address's terms; after, only terms whose field applies to the category stay.
  const keys = fields.length > 0 ? options.map((f) => f.key) : null;
  const [rows, setRows] = useState<Row[]>(() => fromParams(values, keys));
  const [open, setOpen] = useState(false);
  const addressOf = (vals: string[]) => `${categoryId ?? ''}|${vals.join('\n')}`;
  const written = useRef(addressOf(values));

  // The address changed by itself (a view was applied, back or forward, filters cleared, the category changed): show the rows it holds.
  // The category and its terms arrive together, so one key covers both.
  const addressKey = addressOf(values);
  useEffect(() => {
    if (addressKey !== written.current) { written.current = addressKey; setRows(fromParams(values, keys)); }
  }, [addressKey]); // eslint-disable-line react-hooks/exhaustive-deps

  const update = (next: Row[]) => {
    setRows(next);
    const out = specParams(next.map(toTerm));
    written.current = addressOf(out);
    onChange(out);
  };
  const change = (id: number, patch: Partial<Row>) => update(rows.map((r) => (r.id === id ? { ...r, ...patch } : r)));
  const field = (key: string) => options.find((f) => f.key === key);
  const free = options.filter((f) => !rows.some((r) => r.key === f.key));
  const active = values.length;
  const disabled = !categoryId;

  return (
    <Popover opened={open && !disabled} onChange={setOpen} width={520} position="bottom-start" shadow="md" withArrow trapFocus>
      <Popover.Target>
        <Tooltip label={t('assets.ratingsNeedCategory')} disabled={!disabled}>
          <Button variant="default" disabled={disabled} leftSection={<IconAdjustmentsHorizontal size={16} />} onClick={() => setOpen((o) => !o)}
            rightSection={active > 0 ? <Badge size="xs" circle>{active}</Badge> : null} data-disabled-reason={disabled ? 'category' : undefined}>
            {t('assets.ratings')}
          </Button>
        </Tooltip>
      </Popover.Target>
      <Popover.Dropdown>
        <Stack gap="xs">
          {rows.length === 0 && <Text fz="sm" c="dimmed">{options.length === 0 ? t('assets.ratingsNone') : t('assets.ratingsEmpty')}</Text>}
          {rows.map((r) => {
            const f = field(r.key);
            const label = f ? pick(f.label, f.labelAr) : r.key;
            const unit = f?.unit?.trim();
            const bad = r.kind === 'range' && !rangeOk(r.from, r.to);
            return (
              <Group key={r.id} gap="xs" align="flex-start" wrap="nowrap" data-rating-row={r.key}>
                <Select w={170} aria-label={t('assets.ratingField')} data={[...(f ? [f] : []), ...free].map((x) => ({ value: x.key, label: pick(x.label, x.labelAr) }))}
                  value={f ? r.key : null} placeholder={f ? undefined : label} allowDeselect={false}
                  onChange={(k) => { const nf = k ? field(k) : undefined; if (nf) update(rows.map((x) => (x.id === r.id ? { ...blank(nf.key, kindOf(nf)), id: r.id } : x))); }} />
                {r.kind === 'range' && (
                  <Group gap={6} wrap="nowrap" align="flex-start">
                    <TextInput w={84} inputMode="decimal" aria-label={t('assets.ratingFrom')} placeholder={t('assets.ratingFrom')} value={r.from} error={bad}
                      onChange={(e) => change(r.id, { from: e.currentTarget.value })} />
                    <Text mt={6} c="dimmed">–</Text>
                    <TextInput w={84} inputMode="decimal" aria-label={t('assets.ratingTo')} placeholder={t('assets.ratingTo')} value={r.to} error={bad}
                      onChange={(e) => change(r.id, { to: e.currentTarget.value })} />
                    {unit && <Text mt={6} fz="sm" c="dimmed">{unit}</Text>}
                  </Group>
                )}
                {r.kind === 'choice' && (
                  <MultiSelect flex={1} aria-label={label} data={(f?.options ?? r.values).filter(choiceUsable)} value={r.values} onChange={(v) => change(r.id, { values: v })} clearable />
                )}
                {r.kind === 'contains' && (
                  <TextInput flex={1} aria-label={t('assets.ratingContains')} placeholder={t('assets.ratingContains')} value={r.text} onChange={(e) => change(r.id, { text: e.currentTarget.value })} />
                )}
                <ActionIcon variant="subtle" color="red" mt={2} aria-label={t('assets.ratingRemove')} onClick={() => update(rows.filter((x) => x.id !== r.id))}><IconTrash size={16} /></ActionIcon>
              </Group>
            );
          })}
          {rows.some((r) => r.kind === 'range' && !rangeOk(r.from, r.to)) && <Text fz="xs" c="red">{t('assets.ratingBackwards')}</Text>}
          <Group justify="space-between">
            <Button size="xs" variant="light" leftSection={<IconPlus size={14} />} disabled={rows.length >= SPEC_MAX_ROWS || free.length === 0}
              onClick={() => update([...rows, blank(free[0].key, kindOf(free[0]))])}>{t('assets.addRating')}</Button>
            {rows.length >= SPEC_MAX_ROWS && <Text fz="xs" c="dimmed">{t('assets.ratingsMax', { count: SPEC_MAX_ROWS })}</Text>}
          </Group>
        </Stack>
      </Popover.Dropdown>
    </Popover>
  );
}
