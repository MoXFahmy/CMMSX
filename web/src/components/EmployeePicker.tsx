import { useMemo } from 'react';
import { MultiSelect, Stack, Text } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { get, post } from '@/api/client';
import type { EmployeeLookup, Lookup } from '@/api/types';
import { useTranslation } from 'react-i18next';
import { useQualifications } from '@/components/QualificationSelect';
import { P, useAuth } from '@/auth/AuthContext';
import { checkBody, MAX_CHECKED, pickerOptions, type CheckAnswer, type PickerOption } from '@/lib/qualificationCheck';

export function useEmployees(siteId?: string | null) {
  return useQuery({ queryKey: ['employees', 'lookup', siteId ?? null], queryFn: () => get<EmployeeLookup[]>('/employees/lookup', { siteId: siteId ?? undefined }) });
}

/** What to ask `/qualifications/check` about: a saved work order, or the plan of new work (template, asset, site), on a day. */
export type AssigneeCheck = { workOrderId?: string | null; pmTaskId?: string | null; assetId?: string | null; siteId?: string | null; day?: string | null };

/**
 * The people a job can be given to, in the order the picker shows them, with the qualification check applied when asked for (0.41.0): a blocked person is
 * greyed with the reason, a person who only warns stays pickable with the message. The picker and the form's "Add the team's members" share this.
 */
export function useAssigneeOptions({ siteId, tradeId, check, chosen = [] }: { siteId?: string | null; tradeId?: string | null; check?: AssigneeCheck | null; chosen?: string[] }): { options: PickerOption[]; checking: boolean } {
  const { data } = useEmployees(siteId);
  const { data: trades } = useQuery({ queryKey: ['trades'], queryFn: () => get<Lookup[]>('/trades') });
  const people = useMemo(() => {
    const tradeName = (ids: string[]) => ids.map((id) => trades?.find((t) => t.id === id)?.name).filter(Boolean).join(', ');
    const list = [...(data ?? [])].sort((a, b) => Number(tradeId ? !b.tradeIds.includes(tradeId) : 0) - Number(tradeId ? !a.tradeIds.includes(tradeId) : 0) || a.fullName.localeCompare(b.fullName));
    return list.map((e) => ({ id: e.id, fullName: e.fullName, label: `${e.fullName}${e.tradeIds.length ? ` · ${tradeName(e.tradeIds)}` : ''}${e.isContractor ? ` (${e.company ?? 'contractor'})` : ''}` }));
  }, [data, trades, tradeId]);
  const { t } = useTranslation();
  const { can } = useAuth();
  // An organization with no qualifications has nothing to check: no request. Someone who can't read the catalogue still gets the check (the server decides).
  const { data: catalogue } = useQualifications();
  const nothingSetUp = can(P.peopleView) && (catalogue === undefined || catalogue.length === 0);
  const ids = people.slice(0, MAX_CHECKED).map((p) => p.id);
  const body = check && !nothingSetUp ? checkBody({ ...check, employeeIds: ids }) : null;
  const { data: answer, isLoading: checking } = useQuery({
    queryKey: ['qualifications', 'check', body],
    queryFn: () => post<CheckAnswer>('/qualifications/check', body),
    enabled: !!body && ids.length > 0,
  });
  const notChecked = t('qual.notChecked', { max: MAX_CHECKED });
  const options = useMemo(() => pickerOptions(people, body ? answer : null, chosen, notChecked), [people, body, answer, chosen, notChecked]);
  return { options, checking: !!body && checking };
}

export function EmployeePicker({ value, onChange, label, siteId, tradeId, error, check, helpProps }: {
  value: string[]; onChange: (v: string[]) => void; label: string; siteId?: string | null; tradeId?: string | null; error?: React.ReactNode; check?: AssigneeCheck | null;
  /** The help anchor of the box, passed by the screen as an object with one data-help key (0.44.0). */
  helpProps?: { 'data-help'?: string };
}) {
  const { options } = useAssigneeOptions({ siteId, tradeId, check, chosen: value });
  const reasons = useMemo(() => new Map(options.map((o) => [o.value, o.description])), [options]);
  return (
    <MultiSelect {...helpProps} label={label} data={options.map(({ value: v, label: l, disabled }) => ({ value: v, label: l, disabled }))} value={value} onChange={onChange} searchable clearable error={error} nothingFoundMessage="—"
      renderOption={check ? ({ option }) => (
        <Stack gap={0}>
          <Text fz="sm">{option.label}</Text>
          {reasons.get(option.value) && <Text fz="xs" c={option.disabled ? 'red' : 'yellow.8'}>{reasons.get(option.value)}</Text>}
        </Stack>
      ) : undefined} />
  );
}
