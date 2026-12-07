import { Button, Group } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import { IconCheck, IconPlayerPlay } from '@tabler/icons-react';
import type { WorkOrderStatus } from '@/api/types';
import { TECH_BAR_HEIGHT, TECH_NAV_HEIGHT, finishToo, primaryJobAction, secondaryJobAction } from './jobLayout';

/**
 * The job's actions (0.29.3), fixed above the bottom navigation: the second action (outline) and the main one (filled), wired to the same
 * start (safety steps first), hold and complete flows as before. Complete stays offered on an open or held job. With three buttons the icons
 * go and the text is a little smaller; labels wrap to two lines rather than clip (360 px phones, English and Arabic).
 */
export function JobBar({ status, onStart, onHold, onFinish }: { status: WorkOrderStatus; onStart: () => void; onHold: () => void; onFinish: () => void }) {
  const { t } = useTranslation();
  const primary = primaryJobAction(status);
  const secondary = secondaryJobAction(status);
  const also = finishToo(status);
  if (!primary && !secondary) return null;
  const three = [secondary, primary, also].filter(Boolean).length === 3;
  const look = { h: 52, size: 'md' as const, classNames: { label: 'tech-wrap-label' }, style: (flex: number) => ({ flex, minWidth: 0, paddingInline: 8, fontSize: three ? 15 : 16 }) };
  return (
    <div className="tech-bar" style={{ height: TECH_BAR_HEIGHT, bottom: `calc(${TECH_NAV_HEIGHT}px + env(safe-area-inset-bottom, 0px))` }}>
      <Group gap={8} wrap="nowrap" maw={720} mx="auto" h="100%" px={16}>
        {secondary && (
          <Button variant="default" data-help="tech.job.hold" h={look.h} size={look.size} classNames={look.classNames} style={look.style(1)} onClick={onHold}>{t(secondary === 'pause' ? 'tech.pause' : 'tech.hold')}</Button>
        )}
        {primary && (
          <Button {...(primary === 'start' ? { 'data-help': 'tech.job.start' } : { 'data-help': 'tech.job.finish' })} h={look.h} size={look.size} classNames={look.classNames} style={look.style(three ? 1.4 : 2)} onClick={primary === 'start' ? onStart : onFinish}
            leftSection={three ? undefined : primary === 'start' ? <IconPlayerPlay size={18} /> : <IconCheck size={18} />}>{t(primary === 'start' ? 'tech.startWork' : 'tech.finishJob')}</Button>
        )}
        {also && (
          <Button variant="default" data-help="tech.job.complete" h={look.h} size={look.size} classNames={look.classNames} style={look.style(1)} onClick={onFinish}>{t('tech.complete')}</Button>
        )}
      </Group>
    </div>
  );
}
