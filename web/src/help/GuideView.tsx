import { Alert, Box, Group, Stack, Text, ThemeIcon } from '@mantine/core';
import { Shot } from './Shot';
import { plainHelpText, renderHelpText, type TFn } from './text';
import type { Guide, Note } from './types';

const NOTE_COLOURS: Record<Note, string> = { info: 'blue', tip: 'teal', warning: 'orange' };

/**
 * A guide's steps, shared by the guide page, the drawer and the phone (spec §5): each step's number, its text (two marks only, never HTML),
 * a note step as an Alert, and its picture, or nothing for a step without one. `t` is the guide's language (labels and note titles follow
 * the text); a phone guide read on the desktop (`on`) keeps its pictures at most 360 px wide, and on the phone every picture takes the whole width.
 */
export function GuideView({ guide, t, dir, on = 'desktop' }: { guide: Pick<Guide, 'steps' | 'device'>; t: TFn; dir: 'ltr' | 'rtl'; on?: 'desktop' | 'phone' }) {
  const cap = guide.device === 'phone' && on === 'desktop' ? 360 : undefined;
  return (
    <Stack component="ol" gap="lg" dir={dir} style={{ listStyle: 'none', margin: 0, padding: 0 }}>
      {guide.steps.map((step, i) => (
        <Box component="li" key={i}>
          <Group gap="sm" wrap="nowrap" align="flex-start">
            <ThemeIcon radius="xl" size={26} variant="light" style={{ flexShrink: 0 }}><Text fz="sm" fw={700}>{i + 1}</Text></ThemeIcon>
            <Stack gap="sm" style={{ minWidth: 0, flex: 1 }}>
              {step.note
                ? <Alert color={NOTE_COLOURS[step.note]} title={t(`help.note.${step.note}`)} p="sm">{renderHelpText(step.text, t)}</Alert>
                : <Text>{renderHelpText(step.text, t)}</Text>}
              {step.shot && <Shot shot={step.shot} anchor={step.anchor} n={i + 1} alt={plainHelpText(step.text, t)} dir={dir} cap={cap} fill={on === 'phone'} />}
            </Stack>
          </Group>
        </Box>
      ))}
    </Stack>
  );
}
