import { NumberInput, Select, SimpleGrid, Stack, Textarea, TextInput } from '@mantine/core';
import { planProblem, type PlanKind, type PlanValues } from './clients';

const KINDS: { value: PlanKind; label: string }[] = [
  { value: 'Trial', label: 'Trial' }, { value: 'Paid', label: 'Paid' }, { value: 'Internal', label: 'Internal (CWorks)' },
];

/** The plan's fields, as on the client page and in the new-client modal: kind, limits (empty = no limit), dates (empty Ends on = no end), notes. */
export function PlanForm({ value, onChange }: { value: PlanValues; onChange: (v: PlanValues) => void }) {
  const set = <K extends keyof PlanValues>(k: K, v: PlanValues[K]) => onChange({ ...value, [k]: v });
  const problem = planProblem(value);
  return (
    <Stack gap="sm">
      <Select label="Kind" data={KINDS} value={value.kind} onChange={(v) => v && set('kind', v as PlanKind)} allowDeselect={false} />
      <SimpleGrid cols={{ base: 1, sm: 2 }}>
        <NumberInput label="Office users limit" description="Empty for no limit" min={1} allowDecimal={false} allowNegative={false}
          value={value.officeUserLimit} onChange={(v) => set('officeUserLimit', typeof v === 'number' ? v : '')} />
        <NumberInput label="Technicians limit" description="Empty for no limit" min={0} allowDecimal={false} allowNegative={false}
          value={value.technicianLimit} onChange={(v) => set('technicianLimit', typeof v === 'number' ? v : '')} />
        <TextInput type="date" label="Starts on" value={value.startsOn} onChange={(e) => set('startsOn', e.currentTarget.value)} />
        <TextInput type="date" label="Ends on" description={value.kind === 'Trial' ? 'A trial needs an end date' : 'Read-only from this day. Empty for no end.'} value={value.endsOn} onChange={(e) => set('endsOn', e.currentTarget.value)}
          error={problem && /end/i.test(problem) && value.kind === 'Trial' && !value.endsOn ? problem : undefined} />
      </SimpleGrid>
      <Textarea label="Notes" description="For CWorks only (for example a contract number)" autosize minRows={2} maxLength={2000} value={value.notes} onChange={(e) => set('notes', e.currentTarget.value)} />
    </Stack>
  );
}
