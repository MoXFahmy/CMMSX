import { Button } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import { toggleAnswer, type StepAnswer } from './measure';

const OPTIONS = [['Ok', 'checklist.ok', 'teal'], ['NotOk', 'checklist.notOk', 'red'], ['NotApplicable', 'checklist.na', 'gray']] as const;

/**
 * OK / Not OK / N/A for a checklist step (0.13.0): the chosen answer is shown pressed, and pressing it again clears it.
 * `large` (0.29.3) is the phone's size (50 px touch targets); the web page keeps the small buttons.
 */
export function AnswerButtons({ value, disabled, fullWidth, large, onChange }: {
  value?: StepAnswer | null; disabled?: boolean; fullWidth?: boolean; large?: boolean; onChange: (change: { answer: StepAnswer } | { isDone: false }) => void;
}) {
  const { t } = useTranslation();
  return (
    <Button.Group style={fullWidth ? { width: '100%' } : undefined}>
      {OPTIONS.map(([answer, label, color]) => (
        <Button key={answer} size={large ? 'lg' : 'xs'} color={color} variant={value === answer ? 'filled' : 'default'} aria-pressed={value === answer} disabled={disabled}
          style={{ ...(fullWidth ? { flex: 1, minWidth: 0 } : {}), ...(large ? { paddingInline: 6, fontSize: 15 } : {}) }}
          classNames={large ? { label: 'tech-wrap-label' } : undefined} onClick={() => onChange(toggleAnswer(value, answer))}>{t(label)}</Button>
      ))}
    </Button.Group>
  );
}
