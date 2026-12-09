import { useMemo, useState } from 'react';
import { Accordion, ActionIcon, Badge, Button, Card, Checkbox, ColorInput, Group, Modal, MultiSelect, NumberInput, Select, SimpleGrid, Stack, Switch, Tabs, Text, TextInput, Textarea, Tooltip } from '@mantine/core';
import { useDisclosure } from '@mantine/hooks';
import { useForm, type UseFormReturnType } from '@mantine/form';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { DataTable } from 'mantine-datatable';
import { IconCertificate, IconPlus, IconSearch } from '@tabler/icons-react';
import { del, get, post, put } from '@/api/client';
import type { Employee, Lookup, SupplierLookup, Team, User } from '@/api/types';
import { WorkingHoursEditor, organizationHours } from '@/components/WorkingHoursEditor';
import type { WorkingDay } from '@/components/workingHours';
import { useTeams } from '@/components/teams';
import { P, useAuth } from '@/auth/AuthContext';
import { PageHeader } from '@/components/PageHeader';
import { LookupTable } from '@/components/LookupTable';
import { useHierarchy } from '@/components/LocationPicker';
import { confirmDelete } from '@/components/confirm';
import { AnonymiseModal } from '@/components/AnonymiseModal';
import { fmtMoney, handleFormError, notifyError, notifySuccess, notifyWarning } from '@/components/utils';
import { ActiveChip } from '@/components/ActiveChip';
import { CrewTypesTab } from './CrewTypesTab';
import { PersonQualifications } from './PersonQualifications';
import { QualificationsTab } from './QualificationsTab';
import { qualificationName, savedWarnings, showPicker, teamBody, type CrewType } from './qualifications';
import { helpFirst } from '@/help/shell/anchor';

export function PeoplePage() {
  const { t } = useTranslation();
  const { can } = useAuth();
  const [tab, setTab] = useState<string | null>('people');
  return (
    <>
      <PageHeader title={t('people.title')} subtitle={t('people.subtitle')} />
      <Tabs value={tab} onChange={setTab} keepMounted={false}>
        <Tabs.List mb="lg"><Tabs.Tab data-help="ppl.tab.people" value="people">{t('people.peopleTab')}</Tabs.Tab><Tabs.Tab data-help="ppl.tab.teams" value="teams">{t('teams.tab')}</Tabs.Tab><Tabs.Tab data-help="ppl.tab.trades" value="trades">{t('people.tradesTab')}</Tabs.Tab>
          <Tabs.Tab data-help="ppl.tab.qualifications" value="qualifications">{t('qual.tab')}</Tabs.Tab><Tabs.Tab data-help="ppl.tab.crew-types" value="crewTypes">{t('qual.crewTab')}</Tabs.Tab></Tabs.List>
        <Tabs.Panel value="people"><EmployeesTable /></Tabs.Panel>
        <Tabs.Panel value="teams"><TeamsTable /></Tabs.Panel>
        <Tabs.Panel value="trades"><LookupTable path="/trades" title={t('people.trades')} newLabel={t('people.newTrade')} editable={can(P.peopleManage)} withColor /></Tabs.Panel>
        <Tabs.Panel value="qualifications"><QualificationsTab editable={can(P.peopleManage)} /></Tabs.Panel>
        <Tabs.Panel value="crewTypes"><CrewTypesTab editable={can(P.peopleManage)} /></Tabs.Panel>
      </Tabs>
    </>
  );
}

function EmployeesTable() {
  const { t } = useTranslation();
  const { can, me } = useAuth();
  const qc = useQueryClient();
  const editable = can(P.peopleManage);
  const [search, setSearch] = useState('');
  const { data, isFetching } = useQuery({ queryKey: ['employees', 'list'], queryFn: () => get<Employee[]>('/employees') });
  const { data: trades } = useQuery({ queryKey: ['trades'], queryFn: () => get<Lookup[]>('/trades') });
  const { data: users } = useQuery({ queryKey: ['users'], queryFn: () => get<User[]>('/users'), enabled: can(P.usersManage) });
  const { data: h } = useHierarchy();
  // Contractor companies (0.17.0): a person working for one counts as contractor cost.
  const { data: companies } = useQuery({ queryKey: ['suppliers', 'lookup', 'contractor'], queryFn: () => get<SupplierLookup[]>('/suppliers/lookup', { role: 'contractor' }) });
  const [opened, m] = useDisclosure();
  const [editing, setEditing] = useState<Employee | null>(null);
  const [anonymise, setAnonymise] = useState<{ employeeId: string } | null>(null);
  const [qualFor, setQualFor] = useState<Employee | null>(null);
  const currency = me?.tenant.settings.currency ?? 'USD';
  const blank = blankEmployee;
  const form = useForm({ initialValues: blank });
  // Shadow sync (0.45.0): CMX copies the people from 4CSQL, so every field is look-only; only the link to a sign-in can be set here.
  const shadow = !!me?.subscription?.shadow;
  const open = (e: Employee | null) => {
    setEditing(e);
    form.setValues(e ? { code: e.code, fullName: e.fullName, jobTitle: e.jobTitle ?? '', email: e.email ?? '', phone: e.phone ?? '', tradeIds: e.tradeIds, siteIds: e.siteIds,
      hourlyRate: e.hourlyRate ?? '', overtimeRate: e.overtimeRate ?? '', isContractor: e.isContractor, company: e.company ?? '', companyId: e.companyId ?? null, userId: e.userId ?? null, notes: e.notes ?? '', isActive: e.isActive,
      workingHours: e.workingHours?.length ? e.workingHours : null } : blank);
    form.clearErrors(); m.open();
  };
  const submit = form.onSubmit(async (v) => {
    const save = employeeSave(shadow, editing, v);
    try { if (save.method === 'put') await put(save.path, save.body); else await post(save.path, save.body); notifySuccess(t('common.saved')); await qc.invalidateQueries({ queryKey: ['employees'] }); m.close(); }
    catch (e) { handleFormError(form, e); }
  });
  const tradeName = (id: string) => trades?.find((x) => x.id === id)?.name ?? '?';
  const rows = useMemo(() => (data ?? []).filter((e) => !search || `${e.fullName} ${e.code} ${e.company ?? ''}`.toLowerCase().includes(search.toLowerCase())), [data, search]);
  return (
    <Card p={0}>
      <Group justify="space-between" p="md">
        <TextInput data-help="ppl.list.search" placeholder={t('common.search')} leftSection={<IconSearch size={16} />} value={search} onChange={(e) => setSearch(e.currentTarget.value)} w={260} />
        {editable && !shadow && <Button data-help="people.list.new" size="xs" leftSection={<IconPlus size={14} />} onClick={() => open(null)}>{t('people.new')}</Button>}
      </Group>
      <DataTable minHeight={160} fetching={isFetching} records={rows} noRecordsText={t('common.noRecords')} highlightOnHover
        rowClassName={() => (editable ? 'clickable-row' : '')} onRowClick={({ record }) => editable && open(record)}
        columns={[
          { accessor: 'fullName', title: t('common.name'), render: (e, i) => <Stack {...helpFirst(i, 'ppl.list.first')} gap={0}><Text fz="sm" fw={500}>{e.fullName}</Text><Text fz="xs" c="dimmed">{e.code}{e.jobTitle && ` · ${e.jobTitle}`}</Text></Stack> },
          { accessor: 'tradeIds', title: t('people.trades'), render: (e) => <Group gap={4}>{e.tradeIds.map((id) => <Badge key={id} variant="default">{tradeName(id)}</Badge>)}</Group> },
          { accessor: 'isContractor', title: t('common.type'), render: (e) => (e.isContractor ? <Badge color="grape">{e.companyName ?? e.company ?? t('people.contractor')}</Badge> : <Text fz="sm" c="dimmed">{t('people.inHouse')}</Text>) },
          { accessor: 'hourlyRate', title: t('people.hourlyRate'), textAlign: 'right', render: (e) => fmtMoney(e.hourlyRate, currency) },
          { accessor: 'openWorkOrders', title: t('people.openWork'), textAlign: 'right' },
          { accessor: 'isActive', title: t('common.status'), render: (e) => (e.anonymisedAt ? <Badge color="dark" variant="light">{t('anonymise.badge')}</Badge>
            : <ActiveChip active={!!e.isActive} />) },
          { accessor: 'qualifications', title: '', textAlign: 'right', render: (e, i) => (
            <Tooltip label={t('qual.person.open')}><ActionIcon {...helpFirst(i, 'ppl.person-qualifications.open')} variant="subtle" aria-label={t('qual.person.open')} onClick={(ev) => { ev.stopPropagation(); setQualFor(e); }}><IconCertificate size={18} /></ActionIcon></Tooltip>) },
        ]} />
      <PersonQualifications person={qualFor} onClose={() => setQualFor(null)} canManage={editable} />
      <AnonymiseModal who={anonymise} onClose={() => setAnonymise(null)} onDone={m.close} />
      <Modal opened={opened} onClose={m.close} title={editing ? t('people.edit') : t('people.new')} size="lg">
        <form onSubmit={submit}><Stack>
          <EmployeeFields form={form} shadow={shadow} trades={trades ?? []} sites={h?.sites ?? []} companies={companies ?? []} users={users} editing={editing}
            orgHours={me ? organizationHours(me.tenant.settings) : []} />
          <Group justify="space-between">
            {editing && !shadow ? <Group gap={4}>
              <Button variant="subtle" color="red" onClick={() => confirmDelete(editing.fullName, async () => { try { await del(`/employees/${editing.id}`); await qc.invalidateQueries({ queryKey: ['employees'] }); m.close(); } catch (e) { notifyError(e); } })}>{t('common.delete')}</Button>
              {/* 0.25.0: someone who has left can be anonymised once they (and their sign-in) are inactive. */}
              {can(P.usersManage) && !editing.isActive && !editing.anonymisedAt && <Button variant="subtle" color="gray" onClick={() => setAnonymise({ employeeId: editing.id })}>{t('anonymise.action')}</Button>}
            </Group> : <span />}
            <Group><Button variant="default" onClick={m.close}>{t('common.cancel')}</Button>{(!shadow || (editing && users)) && <Button data-help="ppl.form.save" type="submit" loading={form.submitting}>{t('common.save')}</Button>}</Group>
          </Group>
        </Stack></form>
      </Modal>
    </Card>
  );
}

export const blankEmployee = { code: '', fullName: '', jobTitle: '', email: '', phone: '', tradeIds: [] as string[], siteIds: [] as string[], hourlyRate: '' as number | '', overtimeRate: '' as number | '',
  isContractor: false, company: '', companyId: null as string | null, userId: null as string | null, notes: '', isActive: true, workingHours: null as WorkingDay[] | null };
export type EmployeeValues = typeof blankEmployee;

/**
 * What Save sends. In shadow sync (0.45.0) only the sign-in link can change, so it goes to the login route (204, or 400 when that login belongs to
 * another person); otherwise the whole person goes to the employee routes.
 */
export function employeeSave(shadow: boolean, editing: Pick<Employee, 'id'> & { rowVersion?: string } | null, v: EmployeeValues):
  { method: 'put' | 'post'; path: string; body: object } {
  if (shadow && editing) return { method: 'put', path: `/employees/${editing.id}/login`, body: { userId: v.userId } };
  // No hours of their own = an empty list (back to the site's or the organization's).
  const body = { ...v, hourlyRate: v.hourlyRate === '' ? null : v.hourlyRate, overtimeRate: v.overtimeRate === '' ? null : v.overtimeRate, rowVersion: editing?.rowVersion,
    workingHours: v.workingHours ?? [], companyId: v.isContractor ? v.companyId : null };
  return editing ? { method: 'put', path: `/employees/${editing.id}`, body } : { method: 'post', path: '/employees', body };
}

/** The person's fields. In shadow sync every one is disabled except the Login, the one thing an administrator can still set (0.45.0). */
export function EmployeeFields({ form, shadow, trades, sites, companies, users, editing, orgHours }: {
  form: UseFormReturnType<EmployeeValues>; shadow: boolean; trades: Lookup[]; sites: { id: string; name: string }[]; companies: SupplierLookup[]; users: User[] | undefined;
  editing: Employee | null; orgHours: WorkingDay[];
}) {
  const { t } = useTranslation();
  return (
    <>
          <SimpleGrid cols={{ base: 1, sm: 3 }}>
            <TextInput data-help="ppl.form.code" label={t('people.code')} disabled={shadow} required {...form.getInputProps('code')} />
            <TextInput data-help="ppl.form.name" label={t('common.name')} disabled={shadow} required style={{ gridColumn: 'span 2' }} {...form.getInputProps('fullName')} />
          </SimpleGrid>
          <SimpleGrid cols={{ base: 1, sm: 3 }}>
            <TextInput label={t('settings.jobTitle')} disabled={shadow} {...form.getInputProps('jobTitle')} />
            <TextInput label={t('auth.email')} disabled={shadow} {...form.getInputProps('email')} />
            <TextInput label={t('settings.phone')} disabled={shadow} {...form.getInputProps('phone')} />
          </SimpleGrid>
          <MultiSelect data-help="ppl.form.trades" label={t('people.trades')} disabled={shadow} data={trades.map((x) => ({ value: x.id, label: x.name }))} searchable clearable {...form.getInputProps('tradeIds')} />
          <MultiSelect data-help="ppl.form.sites" label={t('people.sites')} disabled={shadow} description={t('people.sitesHint')} data={sites.map((s) => ({ value: s.id, label: s.name }))} clearable {...form.getInputProps('siteIds')} />
          <SimpleGrid cols={2}>
            <NumberInput data-help="ppl.form.rate" label={t('people.hourlyRate')} disabled={shadow} min={0} decimalScale={2} {...form.getInputProps('hourlyRate')} />
            <NumberInput label={t('people.overtimeRate')} disabled={shadow} min={0} decimalScale={2} {...form.getInputProps('overtimeRate')} />
          </SimpleGrid>
          <Group grow align="flex-end">
            <Switch label={t('people.contractor')} disabled={shadow} {...form.getInputProps('isContractor', { type: 'checkbox' })} />
            {form.values.isContractor && <TextInput label={t('people.company')} disabled={shadow} {...form.getInputProps('company')} />}
          </Group>
          {form.values.isContractor && <Select label={t('people.companyLink')} disabled={shadow} description={t('people.companyLinkHint')} clearable searchable
            data={[...companies.map((c) => ({ value: c.id, label: c.name })),
              ...(editing?.companyId && !companies.some((c) => c.id === editing.companyId) ? [{ value: editing.companyId, label: editing.companyName ?? '—' }] : [])]}
            {...form.getInputProps('companyId')} />}
          {users && <Select data-help="people.form.login" label={t('people.login')} description={t('people.loginHint')} clearable searchable data={users.filter((u) => !u.isServiceAccount).map((u) => ({ value: u.id, label: `${u.fullName} (${u.email})` }))} {...form.getInputProps('userId')} />}
          <Textarea label={t('common.notes')} disabled={shadow} autosize {...form.getInputProps('notes')} />
          <Accordion variant="contained" chevronPosition="left">
            <Accordion.Item value="hours">
              <Accordion.Control><Text fw={500} fz="sm">{t('hours.person')}</Text></Accordion.Control>
              <Accordion.Panel>
                <WorkingHoursEditor disabled={shadow} value={form.values.workingHours} onChange={(v) => form.setFieldValue('workingHours', v)} error={form.errors.workingHours}
                  inheritLabel={t('hours.useDefault')} inherited={orgHours} />
              </Accordion.Panel>
            </Accordion.Item>
          </Accordion>
          <Checkbox label={t('common.active')} disabled={shadow} {...form.getInputProps('isActive', { type: 'checkbox' })} />
    </>
  );
}

/** Named groups of technicians that work orders and PM schedules can be given to (0.9.0). */
function TeamsTable() {
  const { t } = useTranslation();
  const { can, terms } = useAuth();
  const qc = useQueryClient();
  const editable = can(P.peopleManage);
  const { data, isFetching } = useTeams();
  const { data: employees } = useQuery({ queryKey: ['employees', 'list'], queryFn: () => get<Employee[]>('/employees') });
  const { data: h } = useHierarchy();
  const { data: crewTypes } = useQuery({ queryKey: ['crew-types'], queryFn: () => get<CrewType[]>('/crew-types'), enabled: can(P.peopleView) });
  const [opened, m] = useDisclosure();
  const [editing, setEditing] = useState<Team | null>(null);
  const blank = { code: '', name: '', siteId: null as string | null, color: '', memberIds: [] as string[], isActive: true, leadEmployeeId: null as string | null, crewTypeId: null as string | null };
  const form = useForm({ initialValues: blank });
  const open = (x: Team | null) => {
    setEditing(x);
    form.setValues(x ? { code: x.code, name: x.name, siteId: x.siteId ?? null, color: x.color ?? '', memberIds: x.memberIds, isActive: x.isActive, leadEmployeeId: x.leadEmployeeId ?? null, crewTypeId: x.crewTypeId ?? null } : blank);
    form.clearErrors(); m.open();
  };
  const submit = form.onSubmit(async (v) => {
    const body = teamBody(v, editing?.rowVersion);
    try {
      const saved = editing ? await put(`/teams/${editing.id}`, body) : await post('/teams', body);
      notifySuccess(t('common.saved'));
      // What the save noticed (a lead or member missing a qualification the crew type needs) never blocks it: it is shown after it worked.
      savedWarnings(saved).forEach(notifyWarning);
      await qc.invalidateQueries({ queryKey: ['teams'] }); await qc.invalidateQueries({ queryKey: ['crew-types'] }); m.close();
    } catch (e) { handleFormError(form, e); }
  });
  const person = (id: string) => employees?.find((e) => e.id === id)?.fullName ?? '…';
  // Members: people who work at the team's site (or every site), plus anyone already in it.
  const memberOptions = (employees ?? []).filter((e) => (e.isActive && (!form.values.siteId || e.siteIds.length === 0 || e.siteIds.includes(form.values.siteId)))
    || form.values.memberIds.includes(e.id)).map((e) => ({ value: e.id, label: e.fullName }));
  // Crew types: active ones plus the one already chosen. The field shows only when there is one to pick or one is saved (nothing set up, no new field).
  const crewTypeOptions = crewTypes?.filter((c) => c.isActive || c.id === form.values.crewTypeId).map((c) => ({ value: c.id, label: qualificationName(c) }));
  return (
    <Card p={0}>
      <Group justify="space-between" p="md">
        <Text c="dimmed" fz="sm">{t('teams.hint')}</Text>
        {editable && <Button data-help="ppl.teams.new" size="xs" leftSection={<IconPlus size={14} />} onClick={() => open(null)}>{t('teams.new')}</Button>}
      </Group>
      <DataTable minHeight={160} fetching={isFetching} records={data ?? []} noRecordsText={t('common.noRecords')} highlightOnHover
        rowClassName={() => (editable ? 'clickable-row' : '')} onRowClick={({ record }) => editable && open(record)}
        columns={[
          { accessor: 'name', title: t('common.name'), render: (x) => <Group gap={6} wrap="nowrap">{x.color && <Badge circle size="xs" color={x.color} />}<Stack gap={0}><Text fz="sm" fw={500}>{x.name}</Text><Text fz="xs" c="dimmed">{x.code}</Text></Stack></Group> },
          { accessor: 'siteName', title: terms.site, render: (x) => x.siteName ?? <Text fz="sm" c="dimmed">{t('access.allSites', { sites: terms.sites.toLowerCase() })}</Text> },
          { accessor: 'leadName', title: t('qual.team.leadCol'), render: (x) => x.leadName ?? <Text fz="sm" c="dimmed">—</Text> },
          { accessor: 'memberIds', title: t('teams.members'), render: (x) => <Text fz="sm" lineClamp={1}>{x.memberIds.map(person).join(', ') || '—'}</Text> },
          { accessor: 'isActive', title: t('common.status'), render: (x) => <ActiveChip active={!!x.isActive} /> },
        ]} />
      <Modal opened={opened} onClose={m.close} title={editing ? t('teams.edit') : t('teams.new')} size="lg">
        <form onSubmit={submit}><Stack>
          <SimpleGrid cols={{ base: 1, sm: 3 }}>
            <TextInput data-help="ppl.team.code" label={t('common.code')} required maxLength={50} {...form.getInputProps('code')} />
            <TextInput data-help="ppl.team.name" label={t('common.name')} required style={{ gridColumn: 'span 2' }} {...form.getInputProps('name')} />
          </SimpleGrid>
          <SimpleGrid cols={{ base: 1, sm: 2 }}>
            <Select label={terms.site} placeholder={t('access.allSites', { sites: terms.sites.toLowerCase() })} clearable data={(h?.sites ?? []).map((s) => ({ value: s.id, label: s.name }))}
              {...form.getInputProps('siteId')} />
            <ColorInput label={t('teams.color')} {...form.getInputProps('color')} />
          </SimpleGrid>
          <MultiSelect data-help="ppl.team.members" label={t('teams.members')} searchable clearable data={memberOptions} value={form.values.memberIds}
            onChange={(ids) => { form.setFieldValue('memberIds', ids); if (form.values.leadEmployeeId && !ids.includes(form.values.leadEmployeeId)) form.setFieldValue('leadEmployeeId', null); }} error={form.errors.memberIds} />
          <SimpleGrid cols={{ base: 1, sm: 2 }}>
            <Select data-help="ppl.team.lead" label={t('qual.team.lead')} description={t('qual.team.leadHint')} searchable clearable data={memberOptions.filter((o) => form.values.memberIds.includes(o.value))} {...form.getInputProps('leadEmployeeId')} />
            {crewTypeOptions && showPicker(crewTypeOptions, !!form.values.crewTypeId) && <Select data-help="ppl.team.crew-type" label={t('qual.team.crewType')} description={t('qual.team.crewTypeHint')} searchable clearable
              data={crewTypeOptions} {...form.getInputProps('crewTypeId')} />}
          </SimpleGrid>
          <Checkbox label={t('common.active')} {...form.getInputProps('isActive', { type: 'checkbox' })} />
          <Group justify="space-between">
            {editing ? <Button variant="subtle" color="red" onClick={() => confirmDelete(editing.name, async () => { try { await del(`/teams/${editing.id}`); await qc.invalidateQueries({ queryKey: ['teams'] }); m.close(); } catch (e) { notifyError(e); } })}>{t('common.delete')}</Button> : <span />}
            <Group><Button variant="default" onClick={m.close}>{t('common.cancel')}</Button><Button data-help="ppl.team.save" type="submit" loading={form.submitting}>{t('common.save')}</Button></Group>
          </Group>
        </Stack></form>
      </Modal>
    </Card>
  );
}
