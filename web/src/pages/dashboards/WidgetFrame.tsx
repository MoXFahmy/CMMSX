import type { ReactNode } from 'react';
import { Anchor, Card, Center, Loader, Text, Tooltip } from '@mantine/core';
import { Link } from 'react-router';
import { useTranslation } from 'react-i18next';
import { ApiError } from '@/api/client';
import { Panel } from '@/pages/home/DashboardSections';

/** A widget's frame: its title, an optional link ("Open report", "Open list"…) and its content. */
export function WidgetFrame({ title, to, linkLabel, children }: { title: ReactNode; to?: string | null; linkLabel?: string; children: ReactNode }) {
  return <Panel title={title} aside={to && linkLabel ? <Anchor component={Link} to={to} fz="sm" style={{ whiteSpace: 'nowrap' }}>{linkLabel}</Anchor> : undefined}>{children}</Panel>;
}

export const WidgetLoading = () => <Center h={80}><Loader size="sm" /></Center>;

/** A widget that couldn't load says so in its own frame, with the reason on hover; the rest of the page carries on. */
export function WidgetFailed({ error }: { error: unknown }) {
  const { t } = useTranslation();
  return <Tooltip label={error instanceof Error ? error.message : String(error)}><Text c="dimmed" fz="sm">{t('dashboards.widgetError')}</Text></Tooltip>;
}

/** What a viewer sees in place of a widget they may not see: same size, so the layout doesn't jump. */
export function UnavailableWidget() {
  const { t } = useTranslation();
  return <Card h="100%" mih={96} withBorder style={{ borderStyle: 'dashed', background: 'transparent' }}><Text c="dimmed" fz="sm">{t('dashboards.notAvailable')}</Text></Card>;
}

/** Whether a failed request means "not for you" (gone, hidden, or not allowed) rather than a fault. */
export const isRefused = (error: unknown): boolean => error instanceof ApiError && (error.status === 403 || error.status === 404);
