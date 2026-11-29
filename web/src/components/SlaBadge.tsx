import { Text, Tooltip } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import { fmtDateTime } from './utils';
import { deadlineText, slaColor, type SlaState } from './sla';
import { StatusChip } from './StatusChip';

/** A deadline as "due in 3 h" / "2 h late" / "met", coloured when due soon or late; the exact time on hover. */
export function SlaText({ deadline, state, fz = 'sm' }: { deadline?: string | null; state: SlaState; fz?: string }) {
  const { t } = useTranslation();
  const text = deadlineText(deadline, state, new Date(), t);
  if (!text) return <Text fz={fz} c="dimmed" span>—</Text>;
  // Late / due soon read as chips (icon + word) at the normal size; the small card and caption sizes keep the coloured text.
  if (fz === 'sm' && (state === 'Late' || state === 'Missed' || state === 'DueSoon')) {
    return <Tooltip label={fmtDateTime(deadline)} withArrow><span><StatusChip tone={state === 'DueSoon' ? 'caution' : 'stopped'} label={text} /></span></Tooltip>;
  }
  return (
    <Tooltip label={fmtDateTime(deadline)} withArrow>
      <Text fz={fz} c={slaColor(state)} fw={state === 'Late' ? 600 : undefined} span>{text}</Text>
    </Tooltip>
  );
}
