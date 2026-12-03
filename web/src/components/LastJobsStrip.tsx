import { useState } from 'react';
import { Anchor, Stack, Text, UnstyledButton } from '@mantine/core';
import { IconChevronDown, IconChevronUp } from '@tabler/icons-react';
import { Link } from 'react-router';
import { useTranslation } from 'react-i18next';
import type { CodeRef, LastJob } from '@/api/types';
import { fmtDate } from './utils';

/**
 * "Last time on this asset" (0.31.0): the asset's last finished jobs, one line each, `number · date · symptom → cause → remedy`,
 * each linking to its work order. Folded, it is one line ("Last time: 3 jobs") that opens it. Nothing when there are none.
 */
export function LastJobsStrip({ jobs, folded, asset, newTab, plain }: {
  jobs: LastJob[]; folded?: boolean;
  /** The asset's number, for the heading. */ asset?: string | null;
  /** In a dialog the links open a new tab, so what is typed there isn't lost. */ newTab?: boolean;
  /** Lines without links (the phone's completion sheet, which has no work order pages to open). */ plain?: boolean;
}) {
  const { t, i18n } = useTranslation();
  const [open, setOpen] = useState(!folded);
  if (jobs.length === 0) return null;
  const arrow = i18n.dir(i18n.language) === 'rtl' ? ' ← ' : ' → ';
  const name = (c: CodeRef | null) => (c ? c.name : '—');
  const title = asset ? t('codes.lastTimeOn', { asset }) : t('codes.lastTime');
  const Chevron = open ? IconChevronUp : IconChevronDown;
  return (
    <Stack gap={2}>
      {folded
        ? <UnstyledButton onClick={() => setOpen((o) => !o)} aria-expanded={open}>
          <Text span className="cmx-label">{t('codes.lastTimeFolded', { count: jobs.length })} <Chevron size={12} aria-hidden /></Text>
        </UnstyledButton>
        : <Text className="cmx-label">{title}</Text>}
      {open && jobs.map((j) => {
        const line = <>{j.number} · {fmtDate(j.completedAt)} · <span title={[j.symptom, j.cause, j.remedy].map((c) => c?.code ?? '—').join(arrow)}>
          {name(j.symptom)}{arrow}{name(j.cause)}{arrow}{name(j.remedy)}</span></>;
        return plain
          ? <Text key={j.id} fz="sm" title={j.title}>{line}</Text>
          : <Anchor key={j.id} component={Link} to={`/work-orders/${j.id}`} fz="sm" title={j.title} {...(newTab ? { target: '_blank', rel: 'noopener' } : {})}>{line}</Anchor>;
      })}
    </Stack>
  );
}
