import { lazy, Suspense, useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { ActionIcon, Alert, Anchor, Badge, Box, Button, Card, Center, Chip, Group, Indicator, Loader, Modal, Radio, SegmentedControl, Stack, Switch, Text, TextInput, Title, UnstyledButton, useComputedColorScheme, useMantineColorScheme, VisuallyHidden } from '@mantine/core';
import { modals } from '@mantine/modals';
import { Link, Route, Routes, useLocation, useNavigate } from 'react-router';
import { changeLabelKey } from './changeLabel';
import { CountPage, PartPage, ReceivePage, StockSearchPage } from './StockPages';
import { NewWorkOrderPage } from './JobExtras';
import { useTranslation } from 'react-i18next';
import { notifications } from '@mantine/notifications';
import { IconClock, IconCloudOff, IconCloudCheck, IconCurrentLocation, IconFingerprint, IconList, IconLogout, IconMoon, IconNavigation, IconCertificate, IconPackage, IconRefresh, IconTool, IconScan, IconSearch, IconSun, IconTransferVertical } from '@tabler/icons-react';
import { BIOMETRIC_KEY, biometricAvailable, registerPush, shouldLock, verifyBiometric } from './native';
import { sendPushToken } from './api';
import { PriorityBadge, WoStatusBadge } from '@/components/WorkBadges';
import { fmtDateTime, fromNow } from '@/components/utils';
import { LanguageSwitch } from '@/components/LanguageSwitch';
import { dueLabel } from './due';
import { TECH_NAV_HEIGHT, syncStrip } from './jobLayout';
import { CodeText } from '@/components/CodeText';
import { StatusChip } from '@/components/StatusChip';
import { JobPage } from './JobPage';
import { MyQualificationsPage } from './MyQualificationsPage';
import { MyToolsPage } from './MyToolsPage';
import { showMyQualifications } from './myQualifications';
import { showMyTools } from './tools';
import { PausedNotice } from './PausedNotice';
import { SubscriptionBanner } from '@/components/SubscriptionBanner';
import { SupportBanner } from '@/components/SupportBanner';
import { SupportStrip } from '@/components/SupportStrip';
import { DayPage } from './DayPage';
import { PlacePage } from './PlacePage';
import { NameplatePage } from './NameplatePage';
import { NameplateReviewPage } from './NameplateReviewPage';
import { assetLabel } from './nameplate';
import { ScanPage } from './ScanPage';
import { MODE_KEY, TechProvider, useTech, type Phase } from './useTech';
import { FILE_TRIES, waitsForPhotos, type QueuedChange } from './outbox';
import type { TechJob, TechMapData, TechPlaces } from './types';
import { groupOf, type Chip as ChipValue } from './groups';
import { MapPanel } from './MapPanel';
import { distanceLabel, jobsForChip, located, mapViewShows, measureFix, nearestFirst, notOnMapText, openTheNearest, reportPlace, suggestionsAt } from './techMap';
import { distanceM, type LatLng } from '@/map/geo';
import { getFix } from '@/map/gps';
import { LazyBoundary } from '@/components/LazyBoundary';
import { HelpButton } from '@/help/shell/HelpButton';
import { HelpPicturesRow, useHelpPictures } from '@/help/shell/HelpPicturesRow';
import { HelpProvider } from '@/help/shell/HelpProvider';
import { useHelpDot } from '@/help/shell/useHelpDot';
import { helpFirst } from '@/help/shell/anchor';

// The phone's help pages (0.43.0, D1): loaded when first opened, never with the first page (D2).
const TechHelpPages = lazy(() => import('@/help/tech/TechHelpPages'));

/** Fingerprint/face lock (0.11.0): locked when the app opens or comes back after 5 minutes, if switched on and the phone can. */
function useLock(ready: boolean) {
  const [locked, setLocked] = useState(false);
  const hiddenAt = useRef<number | null>(null);
  const enabled = () => { try { return localStorage.getItem(BIOMETRIC_KEY) === '1'; } catch { return false; } };
  useEffect(() => {
    if (!ready || !enabled()) return;
    void biometricAvailable().then((ok) => { if (ok && shouldLock(true, null, Date.now())) setLocked(true); });
    const onVisibility = () => {
      if (document.hidden) { hiddenAt.current = Date.now(); return; }
      if (enabled() && shouldLock(true, hiddenAt.current, Date.now())) void biometricAvailable().then((ok) => { if (ok) setLocked(true); });
    };
    document.addEventListener('visibilitychange', onVisibility);
    return () => document.removeEventListener('visibilitychange', onVisibility);
  }, [ready]);
  return { locked, unlock: () => { hiddenAt.current = null; setLocked(false); } };
}

/** Push notifications (0.11.0): register once per app start inside the new Android app; a tap opens the job. */
function usePush(ready: boolean) {
  const navigate = useNavigate();
  const done = useRef(false);
  useEffect(() => {
    if (!ready || done.current) return;
    done.current = true;
    void registerPush((token) => void sendPushToken(token), (link) => navigate(link));
  }, [ready, navigate]);
}

function LockScreen({ onUnlock }: { onUnlock: () => void }) {
  const { t } = useTranslation();
  const { signOut } = useTech();
  const tryUnlock = async () => { if (await verifyBiometric(t('techLock.reason'))) onUnlock(); };
  useEffect(() => { void tryUnlock(); }, []); // eslint-disable-line react-hooks/exhaustive-deps
  return (
    <Center mih="100vh" p="md">
      <Stack align="center" maw={320}>
        <IconFingerprint size={56} />
        <Title order={4} ta="center">{t('techLock.title')}</Title>
        <Button fullWidth onClick={() => void tryUnlock()}>{t('techLock.unlock')}</Button>
        <Button fullWidth variant="subtle" onClick={() => void signOut()}>{t('tech.signOut')}</Button>
      </Stack>
    </Center>
  );
}

/** "Unlock with fingerprint or face" (0.11.0): only shown inside the new app on a phone that can. */
function BiometricSetting() {
  const { t } = useTranslation();
  const [can, setCan] = useState(false);
  const [on, setOn] = useState(() => { try { return localStorage.getItem(BIOMETRIC_KEY) === '1'; } catch { return false; } });
  useEffect(() => { void biometricAvailable().then(setCan); }, []);
  if (!can) return null;
  const change = async (next: boolean) => {
    // Turning it on asks once, so nobody locks themselves out with a sensor that doesn't work.
    if (next && !(await verifyBiometric(t('techLock.reason')))) return;
    try { localStorage.setItem(BIOMETRIC_KEY, next ? '1' : '0'); } catch { /* the setting just won't stick */ }
    setOn(next);
  };
  return <Switch data-help="tech.sync.fingerprint" label={t('techLock.setting')} description={t('techLock.settingHint')} checked={on} onChange={(e) => void change(e.currentTarget.checked)} />;
}

/** "Two-step sign-in" (0.30.0): the same page as the full app's My account; it needs a connection, so it shows only while online. */
function TwoStepLink() {
  const { t } = useTranslation();
  const { online } = useTech();
  if (!online) return null;
  return (
    <Group justify="space-between" wrap="nowrap" gap="sm" data-help="tech.sync.two-step">
      <Text fz="sm">{t('twoStep.title')}</Text>
      <Anchor fz="sm" href="/account/two-step" onClick={() => { try { localStorage.setItem(MODE_KEY, 'full'); } catch { /* private mode */ } }}>{t('myTwoStep.manage')}</Anchor>
    </Group>
  );
}

/**
 * The Sync page's help (0.43.0, spec §7): "Help and guides", "What's new" with the dot while there is something unseen, and the help
 * pictures kept on this phone with Download now (only with signal).
 */
function HelpRows() {
  const { t, i18n } = useTranslation();
  const { online } = useTech();
  const dot = useHelpDot();
  const pictures = useHelpPictures(i18n.language === 'ar' ? 'ar' : 'en');
  return (
    <>
      <Anchor component={Link} to="/tech/help" fz="sm" data-help="tech.sync.help">{t('help.menuItem')}</Anchor>
      <Group gap={6} wrap="nowrap">
        <Anchor component={Link} to="/tech/help/new" fz="sm" data-help="tech.sync.whats-new">
          {t('help.whatsNew')}
          {/* The dot's words for a screen reader (the dot alone is only seen). */}
          {dot && <VisuallyHidden>{t('help.newDot')}</VisuallyHidden>}
        </Anchor>
        {dot && <Box w={8} h={8} bg="red.6" style={{ borderRadius: 4 }} aria-hidden />}
      </Group>
      <HelpPicturesRow state={pictures.state} saveData={pictures.saveData} busy={pictures.busy} onDownload={online ? pictures.download : undefined} />
    </>
  );
}

/** The technician view (/tech): works from the phone's copy and sends changes when there is signal. */
export function TechApp() {
  return (
    <TechProvider>
      <TechShell />
    </TechProvider>
  );
}

function TechShell() {
  const { phase, subscription, support, supportVisits } = useTech();
  const locked = useLock(phase === 'ready');
  usePush(phase === 'ready');
  if (phase !== 'ready') return <PhaseScreen phase={phase} />;
  if (locked.locked) return <LockScreen onUnlock={locked.unlock} />;
  return (
    // The help shell (0.43.0): the header's "?", the ? key and the help sheet, only once the phone is ready and unlocked.
    <HelpProvider variant="phone">
      <Box mih="100vh" pb={TECH_NAV_HEIGHT + 8} bg="var(--cmx-canvas)" className="tech-shell">
        <div className="tech-top">
          <Header />
          <SyncStrip />
        </div>
        <Box p="sm" maw={720} mx="auto">
          {support ? <SupportStrip support={support} mb="sm" /> : <SupportBanner names={supportVisits} mb="sm" />}
          <SubscriptionBanner subscription={subscription} mb="sm" />
          <Routes>
            <Route path="/tech" element={<MyJobsPage />} />
            <Route path="/tech/jobs/:id" element={<JobPage />} />
            <Route path="/tech/sync" element={<SyncPage />} />
            <Route path="/tech/day" element={<DayPage />} />
            <Route path="/tech/qualifications" element={<MyQualificationsPage />} />
            <Route path="/tech/tools" element={<MyToolsPage />} />
            <Route path="/tech/scan" element={<ScanPage />} />
            <Route path="/tech/place/:kind/:id" element={<PlacePage />} />
            <Route path="/tech/nameplate/:assetId" element={<NameplatePage />} />
            <Route path="/tech/nameplate-reading/:id" element={<NameplateReviewPage />} />
            <Route path="/tech/stock" element={<StockSearchPage />} />
            <Route path="/tech/parts/:id" element={<PartPage />} />
            <Route path="/tech/counts/:id" element={<CountPage />} />
            <Route path="/tech/receive" element={<ReceivePage />} />
            <Route path="/tech/new-work-order" element={<NewWorkOrderPage />} />
            <Route path="/tech/help" element={<LazyBoundary message="help.loadFailed"><Suspense fallback={<Loader />}><TechHelpPages page="home" /></Suspense></LazyBoundary>} />
            <Route path="/tech/help/new" element={<LazyBoundary message="help.loadFailed"><Suspense fallback={<Loader />}><TechHelpPages page="new" /></Suspense></LazyBoundary>} />
            <Route path="/tech/help/:id" element={<LazyBoundary message="help.loadFailed"><Suspense fallback={<Loader />}><TechHelpPages page="guide" /></Suspense></LazyBoundary>} />
            <Route path="*" element={<MyJobsPage />} />
          </Routes>
        </Box>
        <BottomNav />
      </Box>
    </HelpProvider>
  );
}

function Header() {
  const { t } = useTranslation();
  const { fullName, online, queue, signOut } = useTech();
  const waiting = queue.length;
  const confirmSignOut = () => modals.openConfirmModal({
    title: t('tech.signOut'),
    children: <Text fz="sm">{waiting > 0 ? t('tech.signOutWaiting', { count: waiting }) : t('tech.signOutHint')}</Text>,
    labels: { confirm: t('tech.signOut'), cancel: t('common.cancel') },
    confirmProps: { color: 'red' },
    onConfirm: () => { void signOut().then((ok) => { if (!ok) notifications.show({ color: 'orange', message: t('tech.signOutNeedsSignal') }); }); },
  });
  return (
    <Group justify="space-between" wrap="nowrap" gap={4} ps="sm" pe={4} mih={56} className="tech-header">
      <div style={{ minWidth: 0, flex: 1 }}>
        <Text fw={600} fz="sm" truncate>{t('app.name')}</Text>
        <Text fz="xs" c="dimmed" truncate>{fullName}</Text>
      </div>
      <Group gap={0} wrap="nowrap">
        {/* Below 25em only the icon shows, so the title keeps some room beside the help button; the word stays for a screen reader (styles.css). */}
        <Badge
          data-help="tech.shell.status" variant="light" color={online ? 'teal' : 'gray'} me={4} leftSection={online ? <IconCloudCheck size={12} /> : <IconCloudOff size={12} />}
          className="tech-badge" classNames={{ label: 'tech-badge-label' }}
        >
          {online ? t('tech.online') : t('tech.offline')}
        </Badge>
        {/* The full app needs a connection; without one it would only fail. */}
        {online && <Anchor data-help="tech.shell.full-app" fz="xs" px={4} href="/" onClick={() => { try { localStorage.setItem(MODE_KEY, 'full'); } catch { /* private mode */ } }}>{t('tech.fullApp')}</Anchor>}
        <Indicator label={waiting} size={16} offset={10} disabled={waiting === 0} color={queue.some((c) => c.state === 'failed') ? 'red' : 'orange'}>
          <ActionIcon data-help="tech.shell.sync" component={Link} to="/tech/sync" size={48} variant="subtle" color="gray" aria-label={t('tech.sync')}><IconTransferVertical size={20} /></ActionIcon>
        </Indicator>
        <HelpButton phone />
        <NightToggle />
        <ActionIcon data-help="tech.shell.sign-out" size={48} variant="subtle" color="gray" onClick={confirmSignOut} aria-label={t('tech.signOut')}><IconLogout size={20} /></ActionIcon>
      </Group>
    </Group>
  );
}

/** Night shift (0.29.3): the same colour-scheme setting as the full app (Mantine's own storage). A fixed label, pressed while night shift is on. */
function NightToggle() {
  const { t } = useTranslation();
  const { toggleColorScheme } = useMantineColorScheme();
  const night = useComputedColorScheme('light') === 'dark';
  return (
    <ActionIcon data-help="tech.shell.night" size={48} variant="subtle" color="gray" onClick={() => toggleColorScheme()} aria-label={t('tech.nightMode')} aria-pressed={night}>
      {night ? <IconSun size={20} /> : <IconMoon size={20} />}
    </ActionIcon>
  );
}

/** "No signal · 2 changes saved on this phone" / "2 changes waiting to send", under the header (0.29.3); hidden when online with nothing waiting. */
function SyncStrip() {
  const { t } = useTranslation();
  const { online, queue } = useTech();
  const kind = syncStrip(online, queue.length);
  if (!kind) return null;
  const text = kind === 'waiting' ? t('tech.syncWaiting', { count: queue.length }) : queue.length > 0 ? t('tech.syncStrip', { count: queue.length }) : t('tech.noSignal');
  return (
    <Group gap={8} wrap="nowrap" px={16} mih={32} className="tech-sync-strip" role="status" data-help="tech.shell.strip">
      {kind === 'offline' ? <IconCloudOff size={16} aria-hidden /> : <IconTransferVertical size={16} aria-hidden />}
      <Text fz={12} fw={500} truncate>{text}</Text>
    </Group>
  );
}

function BottomNav() {
  const { t } = useTranslation();
  const { pathname } = useLocation();
  const items = [
    { help: { 'data-help': 'tech.nav.jobs' }, to: '/tech', icon: IconList, label: t('tech.myJobs'), active: pathname === '/tech' || pathname === '/tech/' || pathname.startsWith('/tech/jobs') },
    { help: { 'data-help': 'tech.nav.scan' }, to: '/tech/scan', icon: IconScan, label: t('tech.scan'), active: pathname.startsWith('/tech/scan') || pathname.startsWith('/tech/place') },
    { help: { 'data-help': 'tech.nav.sync' }, to: '/tech/sync', icon: IconTransferVertical, label: t('tech.sync'), active: pathname.startsWith('/tech/sync') },
  ];
  return (
    <Group grow gap={0} wrap="nowrap" className="tech-nav" style={{ height: `calc(${TECH_NAV_HEIGHT}px + env(safe-area-inset-bottom, 0px))` }}>
      {items.map((i) => (
        <UnstyledButton key={i.to} {...i.help} component={Link} to={i.to} h={TECH_NAV_HEIGHT} className="tech-nav-item" data-active={i.active || undefined} aria-current={i.active ? 'page' : undefined}>
          <Stack gap={2} align="center"><i.icon size={22} /><Text fz={12} fw={i.active ? 600 : 500} c="inherit">{i.label}</Text></Stack>
        </UnstyledButton>
      ))}
    </Group>
  );
}

function PhaseScreen({ phase }: { phase: Phase }) {
  const { t } = useTranslation();
  const { queue } = useTech();
  if (phase === 'starting') return <Center h="100vh"><Loader /></Center>;
  const text: Record<Exclude<Phase, 'starting' | 'ready'>, string> = {
    noCopy: t('tech.noCopy'), locked: t('tech.locked'), revoked: t('tech.revoked'), signedOut: t('tech.signedOutBody'), passwordExpired: t('tech.passwordExpired'),
  };
  return (
    <Center mih="100vh" p="md">
      <Card withBorder maw={420}>
        <Stack>
          <Title order={4}>{t('tech.title')}</Title>
          <Text fz="sm">{text[phase as keyof typeof text]}</Text>
          {queue.length > 0 && <Alert color="orange">{t('tech.queueKept', { count: queue.length })}</Alert>}
          <Group grow>
            <Button variant="default" onClick={() => window.location.reload()}>{t('tech.tryAgain')}</Button>
            <Button component="a" href="/login?next=%2Ftech%2F">{t('tech.signIn')}</Button>
          </Group>
        </Stack>
      </Card>
    </Center>
  );
}

/** A job in the list: number, title, asset, priority, status and due; with Nearest first, its distance (the nearest marked). */
function JobCard({ job: j, pending, distance, nearest, index }: { job: TechJob; pending: boolean; distance?: string | null; nearest?: boolean; index: number }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const overdue = groupOf(j) === 'overdue';
  return (
    <Card withBorder p="sm" {...helpFirst(index, 'tech.jobs.first')} onClick={() => navigate(`/tech/jobs/${j.id}`)} style={{ cursor: 'pointer', ...(nearest ? { borderColor: 'var(--mantine-color-blue-6)', borderWidth: 2 } : {}) }}>
      <Group justify="space-between" wrap="nowrap" align="flex-start">
        <div style={{ minWidth: 0 }}>
          <Group gap={6}><Text fz={13} fw={600}><CodeText>{j.number}</CodeText></Text>{pending && <StatusChip tone="warning" label={t('tech.unsent')} />}</Group>
          <Text fz={15} fw={600} lh="22px" lineClamp={2}>{j.title}</Text>
          {j.asset && <Text fz="xs" c="dimmed" lineClamp={1}><CodeText>{j.asset.assetNumber}</CodeText> · {j.asset.name}</Text>}
          {distance && <Text fz="xs" fw={nearest ? 600 : undefined} c={nearest ? 'blue' : 'dimmed'}>{distance}</Text>}
        </div>
        <Stack gap={4} align="flex-end">
          <PriorityBadge value={j.priority} />
          <WoStatusBadge status={j.status} />
          <Text fz="xs" fw={overdue ? 600 : undefined} c={overdue ? 'var(--cmx-stopped-fg)' : 'dimmed'}>{dueLabel(j.dueDate, j.dueAt) ?? '—'}</Text>
        </Stack>
      </Group>
    </Card>
  );
}

function MyJobsPage() {
  const { t } = useTranslation();
  const { bundle, places, queue, lastRefresh, problem, mapsOn, map, mapFailed, online, busy, refresh } = useTech();
  const [search, setSearch] = useState('');
  const [view, setView] = useState<'list' | 'map'>('list');
  const [chip, setChip] = useState<ChipValue>('today');
  // Nearest first and Open the nearest: where the technician stands, kept on this page only (never queued or sent).
  const [fix, setFix] = useState<LatLng | null>(null);
  const [locating, setLocating] = useState<'nearest' | 'open' | null>(null);
  const [spot, setSpot] = useState<LatLng | null>(null);
  const navigate = useNavigate();
  const pending = useMemo(() => new Set(queue.map((c) => c.workOrderId).filter(Boolean)), [queue]);
  const jobs = useMemo(() => {
    const s = search.trim().toLowerCase();
    return (bundle?.jobs ?? []).filter((j) => !s || [j.number, j.title, j.asset?.assetNumber, j.asset?.name].some((x) => x?.toLowerCase().includes(s)));
  }, [bundle, search]);
  const groups = (['overdue', 'today', 'week', 'later'] as const).map((g) => ({ g, items: jobs.filter((j) => groupOf(j) === g) })).filter((x) => x.items.length > 0);
  const withPoints = useMemo(() => (mapsOn ? located(jobs, map) : []), [mapsOn, jobs, map]);
  const nearest = useMemo(() => (fix ? nearestFirst(withPoints, fix) : null), [fix, withPoints]);
  const chipJobs = useMemo(() => (mapsOn && view === 'map' ? jobsForChip(jobs, map, chip) : null), [mapsOn, view, jobs, map, chip]);
  const mapJobs = useMemo(() => (chipJobs?.onMap ?? []).map((x) => ({
    id: x.job.id, number: x.job.number, point: x.point!, src: x.src ?? 0, status: x.job.status, priority: x.job.priority, dueDate: x.job.dueDate ?? null, overdue: groupOf(x.job) === 'overdue',
  })), [chipJobs]);
  const openJob = useCallback((id: string) => navigate(`/tech/jobs/${id}`), [navigate]);

  // One fix, when pressed: Nearest first keeps it for the sort (pressed again, the list goes back to its groups); Open the nearest opens that job.
  const locate = async (kind: 'nearest' | 'open') => {
    if (kind === 'nearest' && fix) { setFix(null); return; }
    setLocating(kind);
    try {
      // Measuring only: a rough or approximate fix still sorts the jobs; only refused permission, no signal or an old app say why.
      const m = await measureFix({ getFix, userAgent: navigator.userAgent, t });
      if ('why' in m) { notifications.show({ color: 'orange', message: m.why }); return; }
      const here = { lat: m.fix.lat, lng: m.fix.lng };
      if (kind === 'nearest') { setFix(here); return; }
      const near = openTheNearest(withPoints, here);
      if (near) openJob(near.job.id);
    } finally { setLocating(null); }
  };
  const anyLocated = withPoints.some((x) => x.point !== null);

  return (
    <Stack gap="sm">
      {problem && <Alert color="orange" p="xs">{problem === 'server' ? t('tech.refreshServerProblem') : problem}</Alert>}
      <Group gap="xs" wrap="nowrap">
        <TextInput data-help="tech.jobs.search" size="lg" style={{ flex: 1, minWidth: 0 }} leftSection={<IconSearch size={18} />} placeholder={t('tech.searchJobs')} value={search} onChange={(e) => setSearch(e.currentTarget.value)} />
        <Button data-help="tech.jobs.day" variant="light" leftSection={<IconClock size={16} />} onClick={() => navigate('/tech/day')}>{t('techDay.title')}</Button>
        <Button data-help="tech.jobs.stock" variant="light" leftSection={<IconPackage size={16} />} onClick={() => navigate('/tech/stock')}>{t('techStock.stock')}</Button>
      </Group>
      {/* 0.41.0: shown only once something is set up (a qualification recorded, a tool held or planned), at the size of the buttons above. */}
      {(showMyQualifications(bundle) || showMyTools(bundle)) && (
        <Group gap="xs">
          {showMyQualifications(bundle) && <Button data-help="tech.jobs.qualifications" variant="light" leftSection={<IconCertificate size={16} />} onClick={() => navigate('/tech/qualifications')}>{t('tech.qualifications.title')}</Button>}
          {showMyTools(bundle) && <Button data-help="tech.jobs.tools" variant="light" leftSection={<IconTool size={16} />} onClick={() => navigate('/tech/tools')}>{t('tech.tools.mine')}</Button>}
        </Group>
      )}
      {/* 0.42.0: with maps on, the list or the map, nearest first and the nearest job, from one fix taken when pressed. */}
      {mapsOn && (
        <Stack gap="xs">
          <SegmentedControl fullWidth value={view} onChange={(v) => setView(v as 'list' | 'map')}
            data={[{ value: 'list', label: <span data-help="tech.jobs.list">{t('techMap.list')}</span> }, { value: 'map', label: <span data-help="tech.jobs.map">{t('map.title')}</span> }]} />
          <Group gap="xs" grow>
            {view === 'list' && <Button variant={fix ? 'filled' : 'light'} leftSection={<IconCurrentLocation size={16} />} loading={locating === 'nearest'} onClick={() => void locate('nearest')}>{t('techMap.nearestFirst')}</Button>}
            <Button data-help="tech.jobs.nearest" variant="light" leftSection={<IconNavigation size={16} />} disabled={!anyLocated} loading={locating === 'open'} onClick={() => void locate('open')}>{t('techMap.openNearest')}</Button>
          </Group>
        </Stack>
      )}
      {mapsOn && view === 'map' && map && chipJobs ? (
        <Stack gap="xs">
          <Chip.Group value={chip} onChange={(v) => setChip(v as ChipValue)}>
            <Group gap="xs">
              <Chip value="today">{t('map.today')}</Chip>
              <Chip value="week">{t('map.thisWeek')}</Chip>
              <Chip value="all">{t('techMap.allMyJobs')}</Chip>
            </Group>
          </Chip.Group>
          <MapPanel styleUrl={map.styleUrl} online={online} h={420} jobs={mapJobs} fix={fix} spot={spot} onOpenJob={openJob} onLongPress={setSpot} />
          {notOnMapText(chipJobs.notOnMap, t) && <Text fz="xs" c="dimmed">{notOnMapText(chipJobs.notOnMap, t)}</Text>}
          <Text data-help="tech.jobs.map-hint" fz="xs" c="dimmed">{t('techMap.holdToReport')}</Text>
        </Stack>
      ) : mapsOn && view === 'map' ? (
        <MapWaiting shows={mapViewShows({ map, online, failed: mapFailed || !!problem, busy })} onRetry={() => void refresh()} />
      ) : nearest ? (
        <Stack gap={6}>
          {nearest.map((x, i) => (
            <JobCard key={x.job.id} index={i} job={x.job} pending={pending.has(x.job.id)} nearest={i === 0 && x.point !== null}
              distance={x.point && fix ? distanceLabel(distanceM(fix, x.point), t) : null} />
          ))}
        </Stack>
      ) : (
        // One element around the groups, the same gap as the page, for the help's box over all of them (0.43.0).
        <Stack gap="sm" data-help="tech.jobs.groups">
          {groups.length === 0 && <Text c="dimmed" ta="center" py="xl">{t('tech.noJobs')}</Text>}
          {groups.map(({ g, items }, gi) => (
            <Stack key={g} gap={6}>
              <Text className="cmx-label" c={g === 'overdue' ? 'var(--cmx-stopped-fg)' : undefined}>{t(`tech.group.${g}`)} · {items.length}</Text>
              {items.map((j, ji) => <JobCard key={j.id} index={groups.slice(0, gi).reduce((n, x) => n + x.items.length, 0) + ji} job={j} pending={pending.has(j.id)} />)}
            </Stack>
          ))}
        </Stack>
      )}
      {bundle?.can?.createWorkOrders && <Anchor data-help="tech.jobs.new" fz="sm" ta="center" onClick={() => navigate('/tech/new-work-order')}>{t('techJob.newWorkOrder')}</Anchor>}
      {lastRefresh && <Text fz="xs" c="dimmed" ta="center">{t('tech.updated', { when: fromNow(new Date(lastRefresh).toISOString()) })}</Text>}
      {map && <ReportSheet spot={spot} map={map} places={places} canCreateWorkOrders={!!bundle?.can?.createWorkOrders} onClose={() => setSpot(null)} />}
    </Stack>
  );
}

/** The map view with no map kept yet (0.42.0): a loader while it comes, "couldn't load" with Try again online, "Connect once…" offline. */
function MapWaiting({ shows, onRetry }: { shows: ReturnType<typeof mapViewShows>; onRetry: () => void }) {
  const { t } = useTranslation();
  if (shows === 'loading') return <Center py="xl"><Loader size="sm" /></Center>;
  if (shows === 'failed') return (
    <Stack align="center" gap="xs" py="md">
      <Text fz="sm" c="dimmed" ta="center">{t('map.loadFailed')}</Text>
      <Button size="xs" variant="light" onClick={onRetry}>{t('map.tryAgain')}</Button>
    </Stack>
  );
  return <Text fz="sm" c="dimmed" ta="center" py="md">{t('techMap.connectOnce')}</Text>;
}

/**
 * 0.42.0 (§6): a long press on the phone's map: the assets and the location on record near the spot to pick from, then **New request**
 * (about the picked asset or location, which the phone's request needs) or **New work order** (its form asks for the place if none is picked).
 */
function ReportSheet({ spot, map, places, canCreateWorkOrders, onClose }: { spot: LatLng | null; map: TechMapData; places?: TechPlaces; canCreateWorkOrders: boolean; onClose: () => void }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const [picked, setPicked] = useState<string | null>(null);
  const near = useMemo(() => (spot ? suggestionsAt(spot, map, places) : null), [spot, map, places]);
  useEffect(() => { setPicked(null); }, [spot]);
  const asset = near?.assets.find((a) => `asset:${a.id}` === picked) ?? null;
  const location = near?.location && picked === `location:${near.location.id}` ? near.location : null;
  const place = reportPlace({ asset, location });
  const nothing = !!near && near.assets.length === 0 && !near.location;
  const request = () => {
    if (!spot || !place) return;
    onClose();
    navigate(`/tech/place/${place.kind}/${place.assetId ?? place.locationId}`, { state: { report: spot } });
  };
  const workOrder = () => {
    if (!spot) return;
    onClose();
    navigate('/tech/new-work-order', { state: { assetId: asset?.id ?? null, locationId: location?.id ?? null, siteId: near?.siteId ?? null, lat: spot.lat, lng: spot.lng } });
  };
  return (
    <Modal opened={!!spot} onClose={onClose} title={t('map.report')}>
      <Stack gap="sm">
        {nothing ? <Text fz="sm" c="dimmed">{t('map.nothingNear')}</Text> : (
          <Radio.Group value={picked} onChange={setPicked}>
            <Stack gap={6}>
              {near?.assets.map((a) => (
                <Radio key={a.id} value={`asset:${a.id}`} label={<><CodeText>{a.assetNumber}</CodeText> · {a.name} · {distanceLabel(a.distanceM, t)}</>} />
              ))}
              {near?.location && <Radio value={`location:${near.location.id}`} label={`${near.location.path ?? near.location.name} · ${distanceLabel(near.location.distanceM, t)}`} />}
            </Stack>
          </Radio.Group>
        )}
        {!place && !nothing && <Text fz="xs" c="dimmed">{t('map.pickNear')}</Text>}
        <Group grow>
          <Button disabled={!place} onClick={request}>{t('map.newRequest')}</Button>
          {canCreateWorkOrders && <Button variant="light" onClick={workOrder}>{t('techJob.newWorkOrder')}</Button>}
        </Group>
      </Stack>
    </Modal>
  );
}

function SyncPage() {
  const { t } = useTranslation();
  const { queue, bundle, places, online, lastRefresh, notes, busy, problem, refresh, drainNow, retry, discard } = useTech();
  const jobNo = (id?: string) => bundle?.jobs.find((j) => j.id === id)?.number ?? '';
  // A nameplate reading's change (0.32.0) names its asset; the others their job.
  // A position from the phone (0.42.0) names its asset or location.
  const placeNo = (p: { kind?: string; id?: string } | null) => p?.kind === 'location'
    ? places?.locations.find((l) => l.id === p.id)?.name ?? ''
    : assetLabel(p?.id ?? '', places, bundle?.jobs) ?? '';
  const whereNo = (c: QueuedChange) => c.type.startsWith('nameplate.')
    ? assetLabel((c.payload as { assetId?: string } | null)?.assetId ?? '', places, bundle?.jobs) ?? ''
    : c.type === 'position.set' ? placeNo(c.payload as { kind?: string; id?: string } | null) : jobNo(c.workOrderId);
  const sorted = [...queue].sort((a, b) => a.seq - b.seq);
  const confirmDiscard = (c: QueuedChange) => modals.openConfirmModal({
    title: t('tech.discardTitle'), children: <Text fz="sm">{t('tech.discardBody')}</Text>,
    labels: { confirm: t('tech.discard'), cancel: t('common.cancel') }, confirmProps: { color: 'red' }, onConfirm: () => { void discard(c); },
  });
  return (
    <Stack gap="sm">
      <PausedNotice />
      <BiometricSetting />
      <TwoStepLink />
      <HelpRows />
      <Card withBorder p="sm">
        <Group justify="space-between">
          <div>
            <Text fw={600}>{online ? t('tech.online') : t('tech.offline')}</Text>
            <Text fz="xs" c="dimmed">{lastRefresh ? t('tech.lastRefresh', { when: fmtDateTime(new Date(lastRefresh).toISOString()) }) : t('tech.neverRefreshed')}</Text>
          </div>
          <Button data-help="tech.sync.refresh" size="xs" variant="default" leftSection={<IconRefresh size={14} />} loading={busy} onClick={() => { void drainNow(true); void refresh(); }}>{t('tech.refreshNow')}</Button>
        </Group>
        {online && <Group mt="xs" justify="space-between" data-help="tech.sync.language"><Text fz="sm">{t('common.language')}</Text><LanguageSwitch onChanged={() => void refresh()} /></Group>}
        {problem && <Alert color="orange" mt="xs" p="xs">{problem === 'server' ? t('tech.refreshServerProblem') : problem}</Alert>}
      </Card>
      <Text className="cmx-label" data-help="tech.sync.queue">{t('tech.waiting')} · {sorted.length}</Text>
      {sorted.length === 0 && <Text c="dimmed" fz="sm" ta="center" py="md">{t('tech.allSent')}</Text>}
      {sorted.map((c) => (
        <Card key={c.clientId} withBorder p="sm">
          <Group justify="space-between" wrap="nowrap" align="flex-start">
            <div style={{ minWidth: 0 }}>
              <Text fz="sm" fw={600}>{t(changeLabelKey(c), { defaultValue: c.type })} <CodeText>{whereNo(c)}</CodeText></Text>
              <Text fz="xs" c="dimmed">{fmtDateTime(c.at)}</Text>
              {c.state !== 'failed' && waitsForPhotos(c, queue) && <Text fz="xs" c="dimmed">{t('techNameplate.waitsForPhotos')}</Text>}
              {c.state === 'failed' && <Text fz="xs" c="red">{c.code === 'tooSlow' ? t('tech.tooSlow', { tries: FILE_TRIES }) : c.message}</Text>}
            </div>
            <StatusChip tone={c.state === 'failed' ? 'stopped' : c.state === 'sending' ? 'running' : 'caution'} label={t(`tech.state.${c.state}`)} />
          </Group>
          {c.state === 'failed' && (
            <Group gap="xs" mt="xs">
              {c.code === 'conflict'
                ? <Button size="xs" onClick={() => void retry(c, true)}>{t('tech.applyMine')}</Button>
                : <Button size="xs" variant="light" onClick={() => void retry(c)}>{t('tech.retry')}</Button>}
              <Button size="xs" variant="subtle" color="red" onClick={() => confirmDiscard(c)}>{t('tech.discard')}</Button>
            </Group>
          )}
        </Card>
      ))}
      {notes.length > 0 && (
        <>
          <Text className="cmx-label">{t('tech.notes')}</Text>
          {notes.map((n, i) => <Alert key={i} p="xs" color="gray"><Text fz="xs">{fmtDateTime(n.at)} · {n.text}</Text></Alert>)}
        </>
      )}
    </Stack>
  );
}
