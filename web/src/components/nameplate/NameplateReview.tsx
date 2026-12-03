import { useState } from 'react';
import { Anchor, Badge, Box, Button, Checkbox, Group, Image, Paper, Stack, Text, Textarea, TextInput } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import type { NameplateReadingView, NameplateSaveInput } from '@/api/types';
import { confirmAction } from '@/components/confirm';
import { notifyError } from '@/components/utils';
import { formatRating } from '@/components/specs';
import { alsoToSend, editAlso, editRow, initialAlso, initialRows, nothingToSave, saveBody, saveErrors, toggleAlso, toggleRow, unitOf, type ReviewRow } from './review';

type Props = {
  reading: NameplateReadingView;
  /** Saves what the person ticked. A refusal is shown here: field messages on their rows, anything else as a notice. */
  onSave: (body: NameplateSaveInput) => Promise<void>;
  /** Offered only when the reading says the person may discard it. */
  onDiscard?: () => Promise<void>;
  /** The phone's narrower layout (0.32.0, Task 17). */
  compact?: boolean;
};

/** A value kept in its own direction inside a sentence (a "400/690 V" inside Arabic stays as written). */
const iso = (s: string) => `⁨${s}⁩`;

/**
 * The nameplate review (0.32.0), on the office web and the phone: the photos, then one row per value the plate gave, each showing what the
 * asset has now against the plate. Ticked rows are saved; nothing is saved until Save. Mount it with `key={reading.id}` so a new reading
 * starts fresh.
 */
export function NameplateReview({ reading, onSave, onDiscard, compact }: Props) {
  const { t, i18n } = useTranslation();
  const [rows, setRows] = useState(() => initialRows(reading.proposal ?? { rows: [], alsoOnPlate: '' }));
  const [also, setAlso] = useState(() => initialAlso(reading.proposal ?? { rows: [], alsoOnPlate: '' }));
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [saving, setSaving] = useState(false);
  const size = compact ? 'xs' : 'sm';

  const edit = (field: string, value: string) => {
    setRows((rs) => editRow(rs, field, value));
    setErrors(({ [field]: _gone, ...rest }) => rest);
  };

  const save = async () => {
    setSaving(true);
    setErrors({});
    try {
      await onSave(saveBody(rows, alsoToSend(also)));
    } catch (err) {
      const byField = saveErrors(err);
      if (!byField) { notifyError(err); return; }
      setErrors(byField);
      const loose = Object.keys(byField).filter((k) => k !== 'alsoOnPlate' && !rows.some((r) => r.field === k));
      if (loose.length) notifyError(new Error(loose.map((k) => byField[k]).join(' ')));
    } finally {
      setSaving(false);
    }
  };

  const discard = () => confirmAction(t('nameplate.discardQuestion'), async () => {
    try { await onDiscard?.(); } catch (err) { notifyError(err); }
  });

  return (
    <Stack gap={compact ? 'xs' : 'sm'} dir={i18n.dir(i18n.language)}>
      {reading.photoIds.length > 0 && (
        <Group gap="xs" wrap="wrap">
          {reading.photoIds.map((id, i) => {
            const url = `/api/attachments/${id}/content`;
            return (
              <Anchor key={id} href={url} target="_blank" rel="noreferrer">
                <Image src={url} alt={t('nameplate.photo', { n: i + 1 })} h={compact ? 72 : 120} w="auto" fit="contain" radius="sm" />
              </Anchor>
            );
          })}
        </Group>
      )}

      {rows.length === 0 && <Text size={size} c="dimmed">{t('nameplate.empty')}</Text>}

      {rows.map((r) => (
        <Row key={r.field} row={r} size={size} compact={!!compact} error={errors[r.field]}
          onToggle={() => setRows((rs) => toggleRow(rs, r.field))} onEdit={(v) => edit(r.field, v)} />
      ))}

      {/* "Also on the plate" is a row too, with its own tick (R30): unticked, Save leaves the asset's text as it is. */}
      <Paper withBorder p={compact ? 6 : 'xs'} radius="sm" data-row="alsoOnPlate">
        <Group wrap="nowrap" align="flex-start" gap="sm">
          <Checkbox checked={also.ticked} onChange={() => setAlso(toggleAlso)} aria-label={t('nameplate.useAlso')} mt={4} />
          <Textarea label={t('nameplate.alsoOnPlate')} description={t('nameplate.alsoHint')} value={also.text} size={size} style={{ flex: 1, minWidth: 0 }}
            autosize minRows={2} maxRows={8} maxLength={4000} error={errors.alsoOnPlate}
            onChange={(e) => { const text = e.currentTarget.value; setAlso((a) => editAlso(a, text)); setErrors(({ alsoOnPlate: _gone, ...rest }) => rest); }} />
        </Group>
        {!also.ticked && <Text size="xs" c="dimmed" mt={4}>{t('nameplate.alsoKept')}</Text>}
      </Paper>

      <Group justify="space-between" gap="xs">
        <Button onClick={() => void save()} loading={saving} size={size}>{t('nameplate.save')}</Button>
        {onDiscard && reading.canDiscard && (
          <Button variant="subtle" color="red" onClick={discard} disabled={saving} size={size}>{t('nameplate.discard')}</Button>
        )}
      </Group>
    </Stack>
  );
}

type RowProps = { row: ReviewRow; size: 'xs' | 'sm'; compact: boolean; error?: string; onToggle: () => void; onEdit: (value: string) => void };

/** One value: its tick, its marks, what it was against the plate, and the box to change it. Same and not-on-the-plate rows only say so. */
function Row({ row: r, size, compact, error, onToggle, onEdit }: RowProps) {
  const { t } = useTranslation();
  const fixed = nothingToSave(r);
  const unit = unitOf(r);
  const plate = r.display ?? formatRating(r.proposed, unit);
  const current = r.current ? formatRating(r.current, unit) : null;
  const newEntry = r.isNewListEntry && r.value === r.proposed && r.proposed
    ? r.field === 'brand' ? t('nameplate.newBrand', { name: r.proposed }) : r.field === 'model' ? t('nameplate.newModel', { name: r.proposed }) : null
    : null;

  return (
    <Paper withBorder p={compact ? 6 : 'xs'} radius="sm" data-row={r.field} data-state={r.state}>
      <Group wrap="nowrap" align="flex-start" gap="sm">
        {fixed
          ? <Box w={20} />
          : <Checkbox checked={r.ticked} onChange={onToggle} aria-label={t('nameplate.useValue', { field: r.label })} mt={4} />}
        <Stack gap={4} style={{ flex: 1, minWidth: 0 }}>
          <Group gap="xs" wrap="wrap">
            <Text fw={600} size={size}>{r.label}</Text>
            {r.state === 'Check' && <Badge color="yellow" variant="light" size={size} data-mark="check">{t('nameplate.check')}</Badge>}
            {r.outOfRange && <Badge color="orange" variant="outline" size={size} data-mark="range">{t('nameplate.outside')}</Badge>}
          </Group>

          {r.state === 'Same' && <Text size={size} c="dimmed">{t('nameplate.sameAs', { value: iso(current ?? plate) })}</Text>}
          {r.state === 'NotOnPlate' && (
            <Text size={size} c="dimmed">{current ? t('nameplate.notOnPlateNow', { value: iso(current) }) : t('nameplate.notOnPlate')}</Text>
          )}
          {r.state === 'Differs' && current && (
            <Text size={size}>{t('nameplate.wasPlate', { current: iso(current), plate: iso(plate) })}</Text>
          )}
          {r.state === 'Check' && (
            <Text size={size} c="dimmed">{current ? t('nameplate.checkCurrent', { value: iso(current) }) : t('nameplate.checkHint')}</Text>
          )}
          {r.converted && r.asPrinted && <Text size={size} c="dimmed">{t('nameplate.converted', { printed: iso(r.asPrinted), value: iso(plate) })}</Text>}
          {newEntry && <Text size={size} c="dimmed">{newEntry}</Text>}

          {!fixed && (
            <TextInput value={r.value ?? ''} onChange={(e) => onEdit(e.currentTarget.value)} size={size} error={error}
              aria-label={r.label} rightSection={unit ? <Text size="xs" c="dimmed">{unit}</Text> : undefined}
              rightSectionPointerEvents="none" rightSectionWidth={unit ? Math.max(36, unit.length * 9 + 16) : undefined} />
          )}
        </Stack>
      </Group>
    </Paper>
  );
}
