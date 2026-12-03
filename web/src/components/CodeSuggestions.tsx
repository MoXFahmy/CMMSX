import type { ReactNode } from 'react';
import { Badge, Group, SimpleGrid, Stack, Text, Tooltip, UnstyledButton, VisuallyHidden } from '@mantine/core';
import { IconCheck, IconSparkles } from '@tabler/icons-react';
import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { get } from '@/api/client';
import type { CodeHistory, CodeRef } from '@/api/types';
import { CodeSelect, codeLabels, useCodeList, type CodePath } from './CodeSelect';
import { rankCodes, reasonKey, type CodeKind, type CodeSuggestion, type Confidence } from './codeSuggest';

/**
 * Suggested codes as chips (0.31.0): high is a filled badge, medium an outlined one, low plain dimmed text, so how sure the
 * suggestion is shows without colour alone. The reason ("4 of the last 6 jobs on this asset") is the tooltip and part of the
 * accessible name. Nothing is ever chosen for the person: a chip only fills the field when clicked. Without `onPick` the chips
 * are read-only (the code check panel). Right to left in Arabic.
 */
export function CodeSuggestions({ suggestions, names, onPick, selected, touch }: {
  suggestions: CodeSuggestion[]; names: Record<string, string>; onPick?: (id: string) => void;
  /** The field's current code: its chip shows as chosen. */
  selected?: string | null;
  /** On the phone (no hover): a press also shows the reason. */
  touch?: boolean;
}) {
  const { t, i18n } = useTranslation();
  if (suggestions.length === 0) return null;
  return (
    <Group gap={6} dir={i18n.dir(i18n.language)} wrap="wrap">
      <Text span fz="xs" c="dimmed">{t('codes.suggested')}</Text>
      {suggestions.map((s) => {
        const { key, values } = reasonKey(s);
        const reason = t(key, values);
        const name = names[s.codeId] ?? s.codeId;
        const chosen = s.codeId === selected;
        const label = t('codes.suggestionLabel', { code: name, level: t(`ai.confidence.${s.confidence.toLowerCase()}`), reason });
        const check = chosen ? <IconCheck size={12} aria-hidden /> : null;
        const variant = s.confidence === 'High' ? 'filled' : 'outline';
        // Read-only chips (the code check panel) are plain text, not buttons that do nothing; their level and reason are read out as text.
        const spoken = <VisuallyHidden>{`, ${t(`ai.confidence.${s.confidence.toLowerCase()}`)}: ${reason}`}</VisuallyHidden>;
        const chip = !onPick
          ? s.confidence === 'Low'
            ? <Text span fz="xs" c="dimmed" data-confidence={s.confidence}>{name}{spoken}</Text>
            : <Badge component="span" variant={variant} size="md" tt="none" data-confidence={s.confidence}>{name}{spoken}</Badge>
          : s.confidence === 'Low'
            ? <UnstyledButton data-confidence={s.confidence} aria-label={label} aria-pressed={chosen} onClick={() => onPick(s.codeId)}>
              <Text span fz="xs" c="dimmed" td="underline">{check}{name}</Text>
            </UnstyledButton>
            : <Badge component="button" type="button" variant={variant} size="md" tt="none" leftSection={check} style={{ cursor: 'pointer' }}
              data-confidence={s.confidence} aria-label={label} aria-pressed={chosen} onClick={() => onPick(s.codeId)}>{name}</Badge>;
        return <Tooltip key={s.codeId} label={reason} withArrow events={touch ? { hover: true, focus: true, touch: true } : undefined}>{chip}</Tooltip>;
      })}
    </Group>
  );
}

/** How sure the AI answer was of a code it filled in (0.31.0), in the same three looks as the chips, in the AI's colour. */
export function AiConfidenceMark({ confidence }: { confidence: Confidence | null }) {
  const { t } = useTranslation();
  const label = confidence ? t('codes.aiConfidence', { level: t(`ai.confidence.${confidence.toLowerCase()}`) }) : t('codes.aiPicked');
  return (
    <Badge size="sm" tt="none" color="violet" variant={confidence === 'High' ? 'filled' : confidence === 'Medium' ? 'outline' : 'light'}
      leftSection={<IconSparkles size={12} aria-hidden />} data-confidence={confidence ?? undefined}>{label}</Badge>
  );
}

/** GET /work-orders/{id}/code-history (0.31.0): the codes recorded on like work and the asset's last finished jobs. Fetched once per opening. */
export const useCodeHistory = (workOrderId: string, enabled: boolean) => useQuery({
  queryKey: ['code-history', workOrderId], queryFn: () => get<CodeHistory>(`/work-orders/${workOrderId}/code-history`),
  enabled, staleTime: 5 * 60_000, refetchOnWindowFocus: false, retry: false,
});

export type CodeValues = { symptomId: string | null; failureCodeId: string | null; remedyId: string | null };
export type CodeField = keyof CodeValues;
export type AiCodePicks = Partial<Record<CodeField, { id: string; confidence: Confidence | null }>>;

const FIELDS: { field: CodeField; kind: CodeKind; path: CodePath; label: string }[] = [
  { field: 'symptomId', kind: 'Symptom', path: '/symptoms', label: 'codes.symptom' },
  { field: 'failureCodeId', kind: 'Cause', path: '/failure-codes', label: 'codes.cause' },
  { field: 'remedyId', kind: 'Remedy', path: '/remedies', label: 'codes.remedy' },
];

/**
 * The suggestions for each code field from the history (0.31.0): causes ranked with the symptom now chosen, remedies with the
 * cause now chosen. Inactive codes come from the lists the pickers already load. Empty until the history has loaded.
 */
export function useCodeSuggestions(history: CodeHistory | undefined, values: CodeValues) {
  const lists = { symptomId: useCodeList('/symptoms').data, failureCodeId: useCodeList('/failure-codes').data, remedyId: useCodeList('/remedies').data };
  return Object.fromEntries(FIELDS.map(({ field, kind }) => {
    const { names, inactive } = codeLabels(lists[field]);
    const suggestions = history ? rankCodes(history, kind, values.symptomId, values.failureCodeId, inactive) : [];
    return [field, { names, suggestions }];
  })) as Record<CodeField, { names: Record<string, string>; suggestions: CodeSuggestion[] }>;
}

/**
 * The symptom, cause and remedy pickers with suggestion chips under each (0.31.0), for the completion form and code corrections.
 * The cause picker pairs with the symptom chosen in the form, the remedy picker with the cause chosen in the form.
 */
export function SuggestedCodeFields({ history, values, onChange, current, errors, ai }: {
  history: CodeHistory | undefined; values: CodeValues; onChange: (field: CodeField, value: string | null) => void;
  /** The record's codes as the detail gives them, shown before the lists load. */
  current?: { symptom?: CodeRef | null; failureCode?: CodeRef | null; remedy?: CodeRef | null };
  errors?: Partial<Record<CodeField, ReactNode>>;
  /** Codes the AI filled in, with how sure it was: the mark shows while the field still holds the AI's code. */
  ai?: AiCodePicks;
}) {
  const { t } = useTranslation();
  const suggested = useCodeSuggestions(history, values);
  const currentOf: Record<CodeField, CodeRef | null> = { symptomId: current?.symptom ?? null, failureCodeId: current?.failureCode ?? null, remedyId: current?.remedy ?? null };
  const pairing = { symptomId: undefined, failureCodeId: 'symptomCause', remedyId: 'causeRemedy' } as const;
  const pairedWith = { symptomId: null, failureCodeId: values.symptomId, remedyId: values.failureCodeId };
  return (
    <SimpleGrid cols={{ base: 1, sm: 3 }}>
      {FIELDS.map(({ field, path, label }) => {
        const pick = ai?.[field];
        return (
          <Stack key={field} gap={6}>
            <CodeSelect path={path} label={t(label)} value={values[field]} onChange={(v) => onChange(field, v)} current={currentOf[field]}
              pairing={pairing[field]} pairedWith={pairedWith[field]} error={errors?.[field]} />
            {pick && pick.id === values[field] && <div><AiConfidenceMark confidence={pick.confidence} /></div>}
            <CodeSuggestions suggestions={suggested[field].suggestions} names={suggested[field].names} selected={values[field]}
              onPick={(id) => onChange(field, id)} />
          </Stack>
        );
      })}
    </SimpleGrid>
  );
}
