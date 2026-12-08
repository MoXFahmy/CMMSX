import { useMemo } from 'react';
import { ActionIcon, Box, Button, Card, Chip, Group, Loader, Paper, ScrollArea, SegmentedControl, Select, Stack, Switch, Text, Tooltip } from '@mantine/core';
import { isOutside } from '@/components/accessWindows';
import { notifications } from '@mantine/notifications';
import { useQuery } from '@tanstack/react-query';
import { useNavigate, useSearchParams } from 'react-router';
import { useTranslation } from 'react-i18next';
import dayjs from 'dayjs';
import { DndContext, PointerSensor, useDraggable, useDroppable, useSensor, useSensors, type DragEndEvent } from '@dnd-kit/core';
import { IconAlertTriangleFilled, IconChevronLeft, IconChevronRight, IconClockExclamation, IconHandStop, IconPlayerPlay, IconPlus, IconTool, IconUsersGroup } from '@tabler/icons-react';
import { get, post } from '@/api/client';
import type { Lookup } from '@/api/types';
import { P, useAuth } from '@/auth/AuthContext';
import { PageHeader } from '@/components/PageHeader';
import { usePlaceFields } from '@/components/place/usePlaceFields';
import { priorityColors } from '@/components/WorkBadges';
import { SlaText } from '@/components/SlaBadge';
import { notifyError } from '@/components/utils';
import { generateNow } from '@/pages/pm/generateNow';
import { useTeams, teamOptions } from '@/components/teams';
import { useQualifications } from '@/components/QualificationSelect';
import { qualificationOptions, showPicker } from '@/pages/people/qualifications';
import { canAssignToMe, capacityOn, cellsByAsset, cellsByPerson, dayOf, days as dayList, groupByTeam, isPm, markFor, NO_ASSET, parseTeamDrop, plannedOn, planMove, teamDropBody, teamDropId, teamDropNotice, TRAY, UNASSIGNED, type Board, type BoardDay, type BoardJob, type BoardTeam, type ForecastRow, type Move } from './board';
import { ContractorBoard } from './ContractorBoard';
import { helpFirst } from '@/help/shell/anchor';

/** When the last drag ended: the click that ends a drag must not also open the work order. */
let lastDragEnd = 0;
/** A line of the grid: a person, asset or Nobody-yet row, or (grouped by team) the header of a team or of the people in none. */
type BoardLine = { kind: 'row'; key: string; label: string; scope: string; lead?: boolean } | { kind: 'team'; team: BoardTeam } | { kind: 'noTeam' };
/** What a card being dragged carries: the job and the row it was dragged from (a person, UNASSIGNED, or a tray). */
type Dragged = { job: BoardJob; row: string };

/** The planning board: open work by day and person (or asset); drag a card to another day or person. */
export function PlanningPage() {
  const { t } = useTranslation();
  const { can, terms, me } = useAuth();
  const [params, setParams] = useSearchParams();
  const view = params.get('view') === 'asset' ? 'asset' : params.get('view') === 'contractor' ? 'contractor' : 'person';
  const span = params.get('span') === 'month' ? 'month' : 'week';
  const anchor = params.get('from') ?? dayjs().format('YYYY-MM-DD');
  const from = span === 'month' ? dayjs(anchor).startOf('month') : dayjs(anchor);
  const to = span === 'month' ? from.endOf('month') : from.add(6, 'day');
  const [fromIso, toIso] = [from.format('YYYY-MM-DD'), to.format('YYYY-MM-DD')];
  const siteId = params.get('siteId');
  const tradeId = params.get('tradeId');
  const teamId = params.get('teamId');
  const locationId = params.get('locationId');
  const stoppedOnly = params.get('stopped') === '1';
  const qualificationId = params.get('qualificationId');
  // The people filter only exists in the people view: the other views neither show nor send it.
  const personQualificationId = view === 'person' ? qualificationId : null;
  // 0.41.0: group the people under their teams (kept in the address like the other view choices).
  const groupTeams = params.get('group') === 'team';
  const set = (patch: Record<string, string | null>) => {
    const next = new URLSearchParams(params);
    for (const [k, v] of Object.entries(patch)) { if (v) next.set(k, v); else next.delete(k); }
    setParams(next, { replace: true });
  };

  // 0.29.5: site and location stay linked (the contractor board is site-only).
  const place = usePlaceFields({
    mode: 'filter', withAsset: false, value: { siteId, locationId, assetId: null },
    onChange: (v) => set({ siteId: v.siteId, locationId: v.locationId }),
  });
  const { data: trades } = useQuery({ queryKey: ['trades'], queryFn: () => get<Lookup[]>('/trades') });
  const { data: teams } = useTeams(siteId);
  const { data: qualifications } = useQualifications();
  const { data, refetch, isFetching } = useQuery({
    queryKey: ['planning-board', fromIso, toIso, siteId, locationId, tradeId, teamId, stoppedOnly, personQualificationId], placeholderData: (prev) => prev,
    queryFn: () => get<Board>('/planning/board', { from: fromIso, to: toIso, siteId, locationId, tradeId, teamId, onlyWhenStopped: stoppedOnly || undefined, qualificationId: personQualificationId ?? undefined }),
    enabled: view !== 'contractor',
  });
  const canEdit = can(P.woEdit);
  const days = useMemo(() => dayList(fromIso, toIso), [fromIso, toIso]);
  const sensors = useSensors(useSensor(PointerSensor, { activationConstraint: { distance: 6 } }));

  const send = async (m: Move, undo?: Move) => {
    try {
      const r = await post<{ warning?: string | null }>('/planning/move', m);
      await refetch();
      const id = `move-${Date.now()}`;
      notifications.show({ id,
        color: r.warning ? 'orange' : 'teal', message: (
          <Group gap="xs" justify="space-between" wrap="nowrap">
            <Text fz="sm">{r.warning ?? t('planning.moved')}</Text>
            {undo && <Button data-help="plan.board.undo" size="compact-xs" variant="subtle" onClick={() => { notifications.hide(id); void send(undo); }}>{t('planning.undo')}</Button>}
          </Group>
        ), autoClose: 6000,
      });
    } catch (e) { notifyError(e); await refetch(); }
  };

  // A card dropped on a team's header (0.41.0): the team's members who work at the site join the work; the server's sentences (who was left off, warnings) are shown as they come.
  const sendTeam = async (job: BoardJob, drop: { teamId: string; day: string | null }) => {
    try {
      const r = await post<{ message?: string | null; warning?: string | null }>('/planning/team', teamDropBody(job.id, drop));
      await refetch();
      const team = data?.teams?.find((x) => x.id === drop.teamId)?.name ?? '';
      const notice = teamDropNotice(r, t('planning.teamAdded', { team, number: job.number }));
      notifications.show({ color: notice.color, message: <Stack gap={2}>{notice.lines.map((x, i) => <Text key={i} fz="sm">{x}</Text>)}</Stack>, autoClose: 10000 });
    } catch (err) { notifyError(err); await refetch(); }
  };

  const onDragEnd = (e: DragEndEvent) => {
    lastDragEnd = Date.now();
    const dragged = e.active.data.current as Dragged | undefined;
    const teamDrop = e.over?.id ? parseTeamDrop(String(e.over.id)) : null;
    if (dragged && teamDrop) { void sendTeam(dragged.job, teamDrop); return; }
    const target = e.over?.id ? String(e.over.id).split('|') : null; // "row|day" (a person in two teams has a third part: the team)
    if (!dragged || !target) return;
    const [row, day] = target;
    const plan = planMove(dragged.job, dragged.row, row, day, view === 'asset' ? 'asset' : 'person');
    if (!plan) return;
    // Dropped on a day none of its access windows touches: allowed, with a warning (0.10.0).
    if (day && day !== TRAY && isOutside(dragged.job.accessWindows, day, me?.tenant.settings.timeZone))
      notifications.show({ color: 'orange', message: t('accessWindows.droppedOutside', { number: dragged.job.number }), autoClose: 8000 });
    void send(plan.move, plan.undo);
  };

  const byPerson = useMemo(() => (data ? cellsByPerson(data) : new Map()), [data]);
  const byAsset = useMemo(() => (data ? cellsByAsset(data) : new Map()), [data]);
  const canAddAway = can(P.peopleManage) || can(P.woEdit);
  // Assign to me: someone who may do the work and is an employee (0.19.0).
  const takeAs = can(P.woExecute) ? me?.employeeId ?? null : null;
  const rows: { key: string; label: string }[] = view === 'person'
    ? [{ key: UNASSIGNED, label: t('planning.unassigned') }, ...(data?.people ?? []).map((p) => ({ key: p.id, label: p.name }))]
    : assetRows(data, t('planning.noAsset'));
  const cells = view === 'person' ? byPerson : byAsset;
  // The switch is for boards that have teams; one that has none shows the people as before.
  const grouped = view === 'person' && groupTeams && (data?.teams?.length ?? 0) > 0 ? groupByTeam(data?.people ?? [], data?.teams ?? []) : null;
  // The board's lines: Nobody yet first, then (grouped) each team's header over its people. A person in two teams has a row under each, told apart by `scope`.
  const lines: BoardLine[] = grouped
    ? [{ kind: 'row', key: UNASSIGNED, label: t('planning.unassigned'), scope: '' },
      ...grouped.flatMap((g): BoardLine[] => [g.team ? { kind: 'team', team: g.team } : { kind: 'noTeam' },
        ...g.people.map((p): BoardLine => ({ kind: 'row', key: p.id, label: p.name, scope: g.team?.id ?? 'none', lead: !!g.team && g.team.leadEmployeeId === p.id }))])]
    : rows.map((r): BoardLine => ({ kind: 'row', key: r.key, label: r.label, scope: '' }));
  const colWidth = span === 'week' ? 150 : 110;
  const shift = (n: number) => set({ from: (span === 'month' ? from.add(n, 'month') : from.add(n * 7, 'day')).format('YYYY-MM-DD') });

  return (
    <>
      <PageHeader title={t('planning.title')} subtitle={t('planning.subtitle')} />
      <Card mb="sm" p="sm">
        <Group gap="sm" wrap="wrap" align="flex-end">
          <SegmentedControl size="xs" value={view} onChange={(v) => set({ view: v === 'person' ? null : v })}
            data={[{ value: 'person', label: t('planning.byPerson') }, { value: 'asset', label: t('planning.byAsset', { asset: terms.asset }) },
              { value: 'contractor', label: t('planning.byContractor') }]} />
          <SegmentedControl size="xs" value={span} onChange={(v) => set({ span: v === 'month' ? 'month' : null })}
            data={[{ value: 'week', label: t('planning.week') }, { value: 'month', label: t('planning.month') }]} />
          <Group data-help="plan.board.week" gap={4}>
            <ActionIcon variant="default" onClick={() => shift(-1)} aria-label={t('planning.previous')}><IconChevronLeft size={16} className="mirror-rtl" /></ActionIcon>
            <Button size="xs" variant="default" onClick={() => set({ from: null })}>{t('planning.today')}</Button>
            <ActionIcon variant="default" onClick={() => shift(1)} aria-label={t('planning.next')}><IconChevronRight size={16} className="mirror-rtl" /></ActionIcon>
          </Group>
          <Text fw={600} fz="sm">{span === 'month' ? from.format('MMMM YYYY') : `${from.format('D MMM')} – ${to.format('D MMM YYYY')}`}</Text>
          <Box w={180}>{place.site}</Box>
          {view !== 'contractor' && <Box w={220}>{place.location}</Box>}
          {view !== 'contractor' && <><Select data-help="plan.board.trade" size="xs" w={160} placeholder={t('wo.trade')} clearable data={(trades ?? []).filter((x) => x.isActive).map((x) => ({ value: x.id, label: x.name }))}
            value={tradeId} onChange={(v) => set({ tradeId: v })} />
          {(teams?.length ?? 0) > 0 && (
            <Select data-help="plan.board.team" size="xs" w={160} placeholder={t('teams.team')} clearable data={teamOptions(teams, teamId)} value={teamId} onChange={(v) => set({ teamId: v })} />
          )}
          {view === 'person' && qualifications && showPicker(qualificationOptions(qualifications, qualificationId ? [qualificationId] : []), !!qualificationId) && (
            <Select size="xs" w={180} placeholder={t('planning.peopleWith')} aria-label={t('planning.peopleWith')} clearable searchable data={qualificationOptions(qualifications, qualificationId ? [qualificationId] : [])}
              value={qualificationId} onChange={(v) => set({ qualificationId: v })} />
          )}
          {view === 'person' && (data?.teams?.length ?? 0) > 0 && (
            <Switch data-help="plan.board.group-team" size="xs" label={t('planning.groupByTeam')} checked={groupTeams} onChange={(e) => set({ group: e.currentTarget.checked ? 'team' : null })} />
          )}
          <Chip size="xs" checked={stoppedOnly} onChange={(v) => set({ stopped: v ? '1' : null })}>{t('accessWindows.onlyWhenStopped')}</Chip></>}
          {isFetching && <Loader size="xs" />}
        </Group>
      </Card>
      {view === 'contractor' ? (
        <ContractorBoard from={fromIso} to={toIso} days={days} siteId={siteId} companyId={params.get('companyId')} categoryId={params.get('categoryId')}
          onFilter={set} canEdit={canEdit} canExec={can(P.woExecute)} />
      ) : !data ? <Loader /> : (
        <DndContext sensors={sensors} onDragEnd={onDragEnd}>
          <Group align="flex-start" gap="sm" wrap="nowrap">
            <ScrollArea type="auto" style={{ flex: 1, minWidth: 0 }}>
              <Box style={{ display: 'grid', gridTemplateColumns: `180px repeat(${days.length}, ${colWidth}px)`, width: 180 + days.length * colWidth }}>
                <Box />
                {days.map((d) => (
                  <Text key={d} fz="xs" fw={600} ta="center" py={4} c={d === dayjs().format('YYYY-MM-DD') ? 'action' : 'dimmed'}
                    style={{ borderBottom: '1px solid var(--mantine-color-default-border)' }}>{dayjs(d).format('ddd D MMM')}</Text>
                ))}
                {lines.map((l) => {
                  if (l.kind === 'team') return <TeamHeader key={`team-${l.team.id}`} team={l.team} days={days} canEdit={canEdit} teamIndex={lines.filter((x) => x.kind === 'team').indexOf(l)} />;
                  if (l.kind === 'noTeam') return <TeamHeader key="no-team" team={null} days={days} canEdit={false} />;
                  return (
                    <Row key={`${l.scope}|${l.key}`} personIndex={view === 'person' ? lines.filter((x) => x.kind === 'row' && x.key !== UNASSIGNED).indexOf(l) : -1} label={l.label} lead={l.lead} scope={l.scope} rowKey={l.key} days={days} cells={cells.get(l.key)} capacity={view === 'person' && l.key !== UNASSIGNED ? (d: string) => capacityOn(data, l.key, d) : undefined}
                      hours={view === 'person' && l.key !== UNASSIGNED ? (d: string) => plannedOn(data, l.key, d) : undefined}
                      day={view === 'person' && l.key !== UNASSIGNED ? (d: string) => dayOf(data, l.key, d) : undefined}
                      addAway={view === 'person' && l.key !== UNASSIGNED && canAddAway ? `/planning/availability?employeeId=${l.key}&add=1` : undefined}
                      canEdit={canEdit} takeAs={takeAs} onChanged={() => void refetch()} onGenerated={() => void refetch()} canGenerate={can(P.pmGenerate)} showStop={view === 'asset'} />
                  );
                })}
              </Box>
            </ScrollArea>
            <Stack data-help="plan.board.jobs" w={260} gap="sm" style={{ flex: 'none' }}>
              <Tray title={t('planning.earlier')} hint={t('planning.earlierHint')} jobs={data.earlier} canEdit={canEdit} />
              <Tray title={t('planning.unscheduled')} hint={t('planning.unscheduledHint')} jobs={data.unscheduled} canEdit={canEdit} firstJobHelp />
            </Stack>
          </Group>
        </DndContext>
      )}
    </>
  );
}

/** Asset rows: every asset with work or upcoming PMs in the range, then work without an asset. */
function assetRows(data: Board | undefined, noAsset: string) {
  const seen = new Map<string, string>();
  for (const j of data?.jobs ?? []) if (j.day) seen.set(j.assetId ?? NO_ASSET, j.assetId ? `${j.assetNumber} · ${j.assetName}` : noAsset);
  // A PM only names a row nobody else has named (its rows carry the asset number only).
  for (const p of data?.pms ?? []) if (!seen.has(p.assetId ?? NO_ASSET)) seen.set(p.assetId ?? NO_ASSET, p.assetId ? `${p.assetNumber ?? ''}` : noAsset);
  return [...seen.entries()].map(([key, label]) => ({ key, label })).sort((a, b) => (a.key === NO_ASSET ? 1 : b.key === NO_ASSET ? -1 : a.label.localeCompare(b.label)));
}

/** A team's header over its people (0.41.0): drop a card on it (on a day, or on the name) to add the team's members who work at the site to the work. */
function TeamHeader({ team, days, canEdit, teamIndex = -1 }: { team: BoardTeam | null; days: string[]; canEdit: boolean; teamIndex?: number }) {
  const { t } = useTranslation();
  const style = { background: 'var(--mantine-color-default-hover)', borderBottom: '1px solid var(--mantine-color-default-border)' } as const;
  return (
    <>
      <TeamHeaderCell id={team ? teamDropId(team.id, null) : null} slot="label" canEdit={canEdit} style={style} hint={t('planning.teamDropHint')}>
        <Group {...helpFirst(teamIndex, 'plan.board.first-team')} gap={4} wrap="nowrap" py={3} pe="xs"><IconUsersGroup size={14} /><Text fz="xs" fw={700} lineClamp={1}>{team ? team.name : t('planning.noTeam')}</Text></Group>
      </TeamHeaderCell>
      {days.map((d) => <TeamHeaderCell key={d} id={team ? teamDropId(team.id, d) : null} slot={d} canEdit={canEdit} style={{ ...style, borderInlineStart: '1px solid var(--mantine-color-default-border)' }} />)}
    </>
  );
}

function TeamHeaderCell({ id, slot, canEdit, style, hint, children }: { id: string | null; slot: string; canEdit: boolean; style: React.CSSProperties; hint?: string; children?: React.ReactNode }) {
  const { setNodeRef, isOver } = useDroppable({ id: id ?? `no-team|${slot}`, disabled: !canEdit || !id });
  return <Box ref={setNodeRef} title={hint} style={{ ...style, background: isOver ? 'var(--cmx-selected)' : style.background, minHeight: 24 }}>{children}</Box>;
}

function Row({ personIndex = -1, label, lead, scope = '', rowKey, days, cells, capacity, hours, day, addAway, canEdit, takeAs, onChanged, canGenerate, onGenerated, showStop }: {
  personIndex?: number; label: string; lead?: boolean; scope?: string; rowKey: string; days: string[]; cells?: Map<string, (BoardJob | ForecastRow)[]>; capacity?: (day: string) => number; hours?: (day: string) => number;
  day?: (day: string) => BoardDay | undefined; addAway?: string; canEdit: boolean; takeAs: string | null; onChanged: () => void; canGenerate: boolean; onGenerated: () => void;
  showStop: boolean;
}) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  return (
    <>
      <Group {...helpFirst(personIndex, 'plan.board.first-person')} gap={4} wrap="nowrap" justify="space-between" py={6} pe="xs" style={{ borderBottom: '1px solid var(--mantine-color-default-border)' }}>
        <Text fz="sm" fw={500} lineClamp={2}>{label}{lead && <Text span fz="xs" c="dimmed"> · {t('qual.team.leadCol')}</Text>}</Text>
        {addAway && <Tooltip label={t('availability.addAway')}><ActionIcon {...helpFirst(personIndex, 'plan.board.away')} size="xs" variant="subtle" aria-label={t('availability.addAway')} onClick={() => navigate(addAway)}><IconPlus size={12} /></ActionIcon></Tooltip>}
      </Group>
      {days.map((d) => (
        <Cell key={d} id={`${rowKey}|${d}|${scope}`} scope={scope} items={cells?.get(d) ?? []} rowKey={rowKey} capacity={capacity?.(d)} hours={hours?.(d)} day={day?.(d)}
          canEdit={canEdit} takeAs={takeAs} onChanged={onChanged} canGenerate={canGenerate} onGenerated={onGenerated} showStop={showStop} />
      ))}
    </>
  );
}

function Cell({ id, scope, items, rowKey, capacity, hours, day, canEdit, takeAs, onChanged, canGenerate, onGenerated, showStop }: {
  id: string; scope: string; items: (BoardJob | ForecastRow)[]; rowKey: string; capacity?: number; hours?: number; day?: BoardDay; canEdit: boolean; takeAs: string | null;
  onChanged: () => void; canGenerate: boolean; onGenerated: () => void; showStop: boolean;
}) {
  const { t } = useTranslation();
  const { setNodeRef, isOver } = useDroppable({ id, disabled: !canEdit });
  const over = capacity !== undefined && (hours ?? 0) > capacity;
  // Time away tints the day in its type's colour (0.19.0).
  const away = day?.slots.find((x) => x.kind === 'Away');
  const tint = away?.color && /^#[0-9a-f]{6}$/i.test(away.color) ? `${away.color}26` : undefined;
  return (
    <Stack ref={setNodeRef} gap={4} p={4} mih={64}
      style={{ borderBottom: '1px solid var(--mantine-color-default-border)', borderInlineStart: '1px solid var(--mantine-color-default-border)',
        background: isOver ? 'var(--cmx-selected)' : over ? 'var(--mantine-color-red-light)' : tint }}>
      {day && day.slots.length > 0 && (
        <Text fz={10} fw={600} lineClamp={1} title={day.slots.map((x) => x.name).join(', ')}>{day.slots.map((x) => (x.hours ? `${x.name} ${x.hours} h` : x.name)).join(' · ')}</Text>
      )}
      {capacity !== undefined && ((hours ?? 0) > 0 || (day?.slots.length ?? 0) > 0) && (
        <Text fz={10} c={over ? 'red' : 'dimmed'} fw={over ? 700 : undefined} ta="end">{t('planning.load', { hours: Math.round((hours ?? 0) * 10) / 10, capacity })}</Text>
      )}
      {items.map((x) => (isPm(x)
        ? <PmCard key={`pm-${x.id}-${x.date}`} pm={x} canGenerate={canGenerate} onGenerated={onGenerated} />
        : <JobCard key={x.id} job={x} row={rowKey} scope={scope} canEdit={canEdit} canTake={canAssignToMe(x, rowKey, !!takeAs, takeAs)} onChanged={onChanged} showStop={showStop} />))}
    </Stack>
  );
}

function JobCard({ helpProps, job, row, scope = '', canEdit, canTake = false, onChanged, showStop = false }: { helpProps?: { 'data-help'?: string }; job: BoardJob; row: string; scope?: string; canEdit: boolean; canTake?: boolean; onChanged?: () => void; showStop?: boolean }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const { attributes, listeners, setNodeRef, transform, isDragging } = useDraggable({ id: `${job.id}|${row}|${scope}`, data: { job, row } satisfies Dragged, disabled: !canEdit });
  const late = job.sla.completion === 'Late' || job.sla.response === 'Late';
  return (
    <Paper ref={setNodeRef} {...helpProps} {...listeners} {...attributes} withBorder p={4} radius="sm" shadow={isDragging ? 'xs' : undefined}
      onClick={() => { if (Date.now() - lastDragEnd > 300) navigate(`/work-orders/${job.id}`); }}
      // touch-action: a finger on a card drags it instead of scrolling the page (tablets).
      style={{ borderInlineStart: `3px solid var(--mantine-color-${priorityColors[job.priority]}-6)`, cursor: canEdit ? 'grab' : 'pointer', opacity: isDragging ? 0.8 : 1,
        touchAction: canEdit ? 'none' : undefined,
        transform: transform ? `translate(${transform.x}px, ${transform.y}px)` : undefined, zIndex: isDragging ? 10 : undefined, background: 'var(--mantine-color-body)' }}>
      <Group justify="space-between" gap={4} wrap="nowrap">
        <Text fz={11} fw={700} c={late ? 'red' : 'action'}>{job.number}</Text>
        <Text fz={9} c="dimmed" tt="uppercase">{t(`woStatus.${job.status}`)}</Text>
      </Group>
      <Text fz={11} lineClamp={2}>{job.title}</Text>
      {(job.onlyWhenStopped || job.outsideWindows) && (
        <Group gap={4}>
          {job.onlyWhenStopped && <Tooltip label={t('accessWindows.onlyWhenStopped')}><IconHandStop size={12} color="var(--mantine-color-red-6)" /></Tooltip>}
          {job.outsideWindows && <Tooltip label={t('accessWindows.outside')}><IconClockExclamation size={12} color="var(--mantine-color-orange-6)" /></Tooltip>}
        </Group>
      )}
      <Marks job={job} />
      {(job.sla.completion === 'Late' || job.sla.completion === 'DueSoon') && <SlaText fz="10px" deadline={job.dueAt} state={job.sla.completion} />}
      {showStop && job.expectedStopHours != null && <Text fz={10} c="red">{t('planning.expectedStop', { hours: job.expectedStopHours })}</Text>}
      {canTake && (
        <Button size="compact-xs" variant="light" mt={2} onPointerDown={(e) => e.stopPropagation()}
          onClick={async (e) => {
            e.stopPropagation();
            try {
              const r = await post<{ warning?: string | null }>('/planning/take', { workOrderId: job.id });
              notifications.show({ color: r.warning ? 'orange' : 'teal', message: r.warning ?? t('planning.taken', { number: job.number }) });
            } catch (err) { notifyError(err); }
            onChanged?.();
          }}>{t('planning.assignToMe')}</Button>
      )}
    </Paper>
  );
}

/** The marks on a card (0.41.0): red when someone on it lacks a qualification a permit needs, amber for a warning and for a tool short on its day. Hover for the server's sentence. */
function Marks({ job }: { job: BoardJob }) {
  const marks = markFor(job);
  if (marks.length === 0) return null;
  const hasQualification = !!(job.qualificationMark && job.qualificationText);
  return (
    <Group gap={4}>
      {marks.map((m, i) => {
        const Icon = i === 0 && hasQualification ? IconAlertTriangleFilled : IconTool;
        return (
          <Tooltip key={i} label={m.text} multiline w={260} withArrow events={{ hover: true, focus: true, touch: true }}>
            <Box component="span" tabIndex={0} role="img" aria-label={m.text} style={{ display: 'inline-flex' }}>
              <Icon size={13} color={m.color === 'red' ? 'var(--mantine-color-red-6)' : 'var(--mantine-color-yellow-7)'} />
            </Box>
          </Tooltip>
        );
      })}
    </Group>
  );
}

function PmCard({ pm, canGenerate, onGenerated }: { pm: ForecastRow; canGenerate: boolean; onGenerated: () => void }) {
  const { t } = useTranslation();
  return (
    <Paper p={4} radius="sm" style={{ border: '1px dashed var(--mantine-color-gray-5)' }}>
      <Text fz={11} fw={600} lineClamp={1}>{pm.code} · {pm.name}</Text>
      {pm.taskName && <Text fz={10} c="dimmed" lineClamp={1}>{pm.taskName}</Text>}
      {canGenerate && (
        <Tooltip label={t('pm.generateNow')}>
          <ActionIcon size="xs" variant="subtle" onClick={() => generateNow(pm.id, pm.date, onGenerated)} aria-label={t('pm.generateNow')}><IconPlayerPlay size={12} /></ActionIcon>
        </Tooltip>
      )}
    </Paper>
  );
}

function Tray({ title, hint, jobs, canEdit, firstJobHelp = false }: { firstJobHelp?: boolean; title: string; hint: string; jobs: BoardJob[]; canEdit: boolean }) {
  const { t } = useTranslation();
  return (
    <Card p="xs">
      <Text fw={600} fz="sm">{title} · {jobs.length}</Text>
      <Text fz="xs" c="dimmed" mb={6}>{hint}</Text>
      <ScrollArea.Autosize mah={360}>
        <Stack gap={4}>
          {jobs.length === 0 && <Text fz="xs" c="dimmed">{t('planning.trayEmpty')}</Text>}
          {jobs.map((j, i) => (
            <Box key={j.id}>
              <JobCard helpProps={firstJobHelp ? helpFirst(i, 'plan.board.first-job') : undefined} job={j} row={TRAY} canEdit={canEdit} />
              {j.day && <Text fz={10} c="dimmed" ps={4}>{t('planning.wasPlanned', { date: dayjs(j.day).format('D MMM') })}</Text>}
            </Box>
          ))}
        </Stack>
      </ScrollArea.Autosize>
    </Card>
  );
}
