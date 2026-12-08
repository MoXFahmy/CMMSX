import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { Anchor } from '@mantine/core';
import { notifications } from '@mantine/notifications';
import { useNavigate } from 'react-router';
import { fetchBundle, fetchMap, fetchMe, fetchNameplateReadings, fetchPlaces, fetchStock, logout, Offline, refreshProblem, sendChange, ServerError, setTechUser, SignedOut } from './api';
import { confirmUser, forgetUser, storedMapsOn, type IdentityDeps } from './identity';
import { drain, retryNow, type QueuedChange, type SendResult } from './outbox';
import { stillShown, type SentChange } from './overlay';
import { clearMap, enqueue, getMeta, idbOutboxStore, loadBundle, loadMap, loadPlaces, loadStock, queued, saveBundle, saveMap, savePlaces, saveStock, setMeta, techDb, wipeCopy } from './store';
import { syncMap } from './mapSync';
import type { TechBundle, TechMapData, TechPlaces, TechStock } from './types';
import { registerTechWorker } from './worker';
import { keepData } from './persist';
import { shadowRefusal, stillPaused } from './pause';
import i18n from '@/i18n';
import { applyListLabels } from '@/components/listLabels';
import { markPasswordExpired } from '@/pages/auth/signIn';
import type { NameplateReadingView } from '@/api/types';
import { POLL_MS } from '@/components/nameplate/review';
import { assetLabel, noticeText, phoneReadings, savedReadings, syncFailure, syncReadings, type NewChange, type PhoneReading } from './nameplate';
import type { Subscription } from '@/subscription';
import type { Support } from '@/support';

/** starting → ready; or why the technician view can't show jobs. */
export type Phase = 'starting' | 'ready' | 'signedOut' | 'passwordExpired' | 'revoked' | 'locked' | 'noCopy';

const LOCK_AFTER_MS = 30 * 24 * 3600_000;
const identity: IdentityDeps = { fetchMe, getMeta, setMeta, wipeCopy };
const REFRESH_EVERY_MS = 15 * 60_000;
const DRAIN_EVERY_MS = 30_000;
/** "full" when this device last chose the full app over the technician view (the Android app opens /tech). */
export const MODE_KEY = 'cmms.tech.mode';

type Note = { at: string; text: string };
type TechState = {
  phase: Phase; userId?: string; fullName?: string; bundle?: TechBundle; places?: TechPlaces; queue: QueuedChange[]; online: boolean;
  /** Parts, stock, counts and orders of my sites (0.11.0). */
  stock?: TechStock;
  /** 0.42.0: maps are on for the organization (as the server last said; false after an offline start by an older app's stored user). */
  mapsOn: boolean;
  /** The phone's map (0.42.0): points of my jobs, rounds, assets, locations and sites, my check-ins; kept for offline use while maps are on. */
  map?: TechMapData;
  /** The last refresh could not fetch the map (the stored copy, if any, is kept). */
  mapFailed: boolean;
  /** Changes the server took that the phone's copy doesn't show yet (shown on top of it like waiting ones). */
  sent: SentChange[];
  lastRefresh?: number; notes: Note[]; busy: boolean;
  /** The organization's subscription as the server last said (0.29.4); unknown until it has been reached. */
  subscription?: Subscription;
  /** 0.30.1: the CWorks operator's own support session (the strip), and the operators of CWorks support visits open now (the banner), as `/auth/me` last said. */
  support?: Support | null; supportVisits?: string[];
  /** The last send was refused because the subscription is read-only: the waiting changes are kept for after renewal. */
  paused: boolean;
  /** Why the last refresh failed, when it wasn't just missing signal ('server': the server failed). */
  problem?: string;
  refresh(): Promise<void>; drainNow(now?: boolean): Promise<void>;
  add(change: { type: string; workOrderId?: string; payload: unknown }, file?: { blob: Blob; fileName: string }): Promise<void>;
  /** Queues several changes in order, then sends (a nameplate press: its photos, then the read). */
  addAll(items: NewChange[]): Promise<void>;
  /** Nameplate readings (0.32.0): mine as the server last listed them, with the presses and answers still on the phone on top. */
  nameplate: PhoneReading[];
  retry(c: QueuedChange, force?: boolean): Promise<void>; discard(c: QueuedChange): Promise<void>;
  /** Signs this device out and wipes the jobs on it (the queue waits for its owner); false when there is no signal. */
  signOut(): Promise<boolean>;
};

const Ctx = createContext<TechState | null>(null);
export const useTech = () => useContext(Ctx)!;
/** For tests: render a page with a state of its own. */
export { Ctx as TechContext };

export function TechProvider({ children }: { children: ReactNode }) {
  const [phase, setPhase] = useState<Phase>('starting');
  const [userId, setUserId] = useState<string>();
  const [fullName, setFullName] = useState<string>();
  const [bundle, setBundle] = useState<TechBundle>();
  // The organization's names for the fixed lists (0.21.0) come with the jobs, so they show offline too.
  const labelsKey = JSON.stringify(bundle?.listLabels ?? {});
  useMemo(() => applyListLabels(i18n, bundle?.listLabels), [labelsKey]); // eslint-disable-line react-hooks/exhaustive-deps
  const [places, setPlaces] = useState<TechPlaces>();
  const [stock, setStock] = useState<TechStock>();
  const [mapsOn, setMapsOn] = useState(false);
  const [map, setMap] = useState<TechMapData>();
  const [mapFailed, setMapFailed] = useState(false);
  const mapsOnRef = useRef(false);
  const [queue, setQueue] = useState<QueuedChange[]>([]);
  const [online, setOnline] = useState(true);
  const [lastRefresh, setLastRefresh] = useState<number>();
  const [notes, setNotes] = useState<Note[]>([]);
  const [busy, setBusy] = useState(false);
  const [sentRaw, setSent] = useState<SentChange[]>([]);
  const [problem, setProblem] = useState<string>();
  const [fetchedAt, setFetchedAt] = useState<number>();
  const [subscription, setSubscription] = useState<Subscription>();
  const [paused, setPaused] = useState(false);
  const [support, setSupport] = useState<Support | null>();
  const [supportVisits, setSupportVisits] = useState<string[]>();
  // Nameplate readings (0.32.0): the server's list, when it was fetched, and the nameplate changes sent since (kept apart from the
  // jobs' sent changes, which are let go by the jobs' own fetch).
  const [readings, setReadings] = useState<NameplateReadingView[]>([]);
  const [readingsAt, setReadingsAt] = useState<number>();
  const [nameplateSent, setNameplateSent] = useState<SentChange[]>([]);
  const syncing = useRef(false);
  const navigate = useNavigate();
  /** For the notices: the latest places and jobs (asset numbers) and navigate, without making the sync depend on them. */
  const latest = useRef({ places, bundle, navigate });
  useEffect(() => { latest.current = { places, bundle, navigate }; }, [places, bundle, navigate]);
  const draining = useRef(false);
  const user = useRef<string | undefined>(undefined);
  /** Whether the server has confirmed who is signed in since the view opened (not yet after an offline start). */
  const confirmed = useRef(false);

  const reloadQueue = useCallback(async () => { if (user.current) setQueue(await queued(user.current)); }, []);

  /** The server said this device was signed out: forget the jobs and places on the phone (the queue stays with its owner). */
  const revoked = useCallback(async () => {
    if (user.current) await wipeCopy(user.current);
    setBundle(undefined); setPlaces(undefined); setStock(undefined); setMap(undefined); setSent([]); setReadings([]); setNameplateSent([]); setPhase('revoked');
  }, []);

  /**
   * The sign-in ended. Revoked: forget the copy (the queue stays). Expired password (0.25.0): nothing is wiped; the sign-in
   * page asks for a new one, and the waiting changes go once the person is back.
   */
  const ended = useCallback(async (e: { revoked: boolean; passwordExpired?: boolean }) => {
    if (e.revoked) { await revoked(); return; }
    if (e.passwordExpired) { markPasswordExpired(); setPhase('passwordExpired'); return; }
    setPhase('signedOut');
  }, [revoked]);

  /** What the server says about the subscription is kept, so the banner shows on an offline start too. */
  const rememberSubscription = useCallback((s: Subscription | undefined) => { setSubscription(s); void setMeta('subscription', s); }, []);

  /** What `/auth/me` says about CWorks support (0.30.1). Not kept for an offline start: a visit is only meaningful while connected. */
  const rememberSupport = useCallback((m: { support?: Support | null; supportVisits?: string[] }) => { setSupport(m.support ?? null); setSupportVisits(m.supportVisits ?? []); }, []);

  /** Whether maps are on (0.42.0), as `/auth/me` last said: kept with the stored user, so an offline start shows the map too. */
  const rememberMaps = useCallback((on: boolean) => { mapsOnRef.current = on; setMapsOn(on); void setMeta('mapsOn', on); }, []);

  /** The server answered: the phone is online. */
  const contact = useCallback(async () => { setOnline(true); await setMeta('lastContactAt', Date.now()); }, []);

  /**
   * Before anything is sent or fetched: is the person whose copy this is still the one signed in? After an offline start
   * the phone only knows who used it last; if someone else signs in, it switches to them (wiping the other copy).
   */
  const ensureUser = useCallback(async (): Promise<boolean> => {
    if (confirmed.current) return true;
    try {
      const { me } = await confirmUser(identity);
      setTechUser(me.userId);
      confirmed.current = true;
      rememberSubscription(me.subscription); rememberSupport(me); rememberMaps(!!me.mapsOn);
      if (!me.employeeId) { window.location.replace('/'); return false; }
      if (me.userId !== user.current) {
        user.current = me.userId; setUserId(me.userId); setFullName(me.fullName);
        setBundle(undefined); setPlaces(undefined); setStock(undefined); setMap(undefined); setSent([]); setNameplateSent([]); setReadingsAt(undefined);
        setNotes((await getMeta<Note[]>(`notes:${me.userId}`)) ?? []);
        setReadings(await savedReadings(me.userId, getMeta));
        await reloadQueue();
      }
      await contact();
      return true;
    } catch (e) {
      if (e instanceof Offline) setOnline(false);
      else if (e instanceof SignedOut) await ended(e);
      return false;
    }
  }, [contact, ended, reloadQueue, rememberMaps, rememberSubscription, rememberSupport]);

  /** A nameplate reading is ready or failed (0.32.0): one notice, which opens it (none while the person is looking at it already). */
  const tell = useCallback((r: NameplateReadingView) => {
    const id = `nameplate-${r.id}`;
    const href = `/tech/nameplate-reading/${r.id}`;
    const open = window.location.pathname.replace(/\/$/, '');
    if (open === href || (r.clientId && open === `/tech/nameplate-reading/${r.clientId}`)) return;
    const { places: p, bundle: b, navigate: go } = latest.current;
    notifications.show({
      id, color: r.status === 'Ready' ? 'teal' : 'orange', autoClose: false,
      message: (
        <Anchor href={href} size="sm" onClick={(e) => { e.preventDefault(); notifications.hide(id); go(href); }}>
          {noticeText(r, assetLabel(r.assetId, p, b?.jobs))}
        </Anchor>
      ),
    });
  }, []);

  /**
   * My nameplate readings (0.32.0), with each refresh and while one is being read: kept for an offline start, and a notice for each
   * newly ready or failed one. Best effort, as the subscription check: without an answer the phone keeps its list and asks again.
   */
  const syncNameplates = useCallback(async (background: boolean) => {
    const id = user.current;
    if (!id || syncing.current) return;
    syncing.current = true;
    const started = Date.now();
    try {
      const r = await syncReadings(id, { fetch: () => fetchNameplateReadings(background), getMeta, setMeta });
      if (!r || user.current !== id) return;
      setReadings(r.readings);
      setReadingsAt(started);
      setNameplateSent((s) => stillShown(s, started));
      for (const x of r.notice) tell(x);
    } catch (e) {
      // Only an ended sign-in is acted on; a failed poll leaves "online" alone and is simply tried again (syncFailure).
      if (syncFailure(e) === 'signedOut') await ended(e as SignedOut);
    } finally { syncing.current = false; }
  }, [ended, tell]);

  // `background`: a timer asked (R49), so the server doesn't count the calls as the person's use.
  const run = useCallback(async (background: boolean) => {
    if (!(await ensureUser())) return;
    const id = user.current;
    if (!id) return;
    setBusy(true);
    try {
      const started = Date.now();
      const current = await loadBundle(id);
      // 0.42.0: how many changes wait on the phone, for the devices list.
      const fresh = await fetchBundle(current?.etag, background, (await queued(id)).length);
      if (fresh) {
        await saveBundle(id, fresh.data, fresh.etag);
        setBundle(fresh.data);
        setFetchedAt(started);
        setSent((s) => stillShown(s, started));
      }
      const saved = await loadPlaces(id);
      const p = await fetchPlaces(saved?.etag, background);
      if (p) { await savePlaces(id, p.data, p.etag); setPlaces(p.data); } else if (saved) setPlaces(saved.data);
      const savedStock = await loadStock(id);
      const st = await fetchStock(savedStock?.etag, background);
      if (st) { await saveStock(id, st.data, st.etag); setStock(st.data); } else if (savedStock) setStock(savedStock.data);
      // A renewal (or a suspension) shows without reopening the app. Best effort: the calls above already decided what a failure means.
      // Without an answer from /me the phone goes on what it knew: on keeps the map coming, otherwise "not known" (undefined) keeps the stored
      // map without asking; only /me answering off forgets it (final review M-f).
      let on: boolean | undefined = mapsOnRef.current || undefined;
      try { const m = await fetchMe(background); rememberSubscription(m.subscription); rememberSupport(m); on = m.mapsOn; rememberMaps(m.mapsOn); if (!stillPaused(m.subscription)) setPaused(false); } catch { /* keep what the phone knew */ }
      // The map (0.42.0), only while maps are on; best effort, so a failure keeps the phone's copy and never fails the refresh.
      const kept = await syncMap(id, on, background, { loadMap, saveMap, clearMap, fetchMap });
      setMap(kept.map); setMapFailed(kept.failed);
      await syncNameplates(background);
      await contact();
      setLastRefresh(Date.now());
      setProblem(undefined);
      // 0.43.0 (spec §7): the help pictures of the offline phone guides, in the app's language, after each good sync. Never awaited, and a
      // failure never reaches `problem`: it only leaves the Sync page's picture count as it was.
      void import('@/help/tech/offline').then((m) => m.syncHelpPicturesNow(i18n.language === 'ar' ? 'ar' : 'en')).catch(() => {});
    } catch (e) {
      setProblem(refreshProblem(e) ?? undefined);
      if (e instanceof Offline && !(e instanceof ServerError)) setOnline(false);
      else if (e instanceof SignedOut) await ended(e);
    } finally { setBusy(false); }
  }, [contact, ended, ensureUser, rememberMaps, rememberSubscription, rememberSupport, syncNameplates]);
  const refresh = useCallback(() => run(false), [run]);
  const refreshOnTimer = useCallback(() => run(true), [run]);

  /** Sends the queue; `now` skips the wait between tries (start, signal back, "Refresh now", a new change). */
  const drainNow = useCallback(async (now = false) => {
    if (draining.current || !(await ensureUser())) return;
    const id = user.current;
    if (!id || draining.current) return;
    draining.current = true;
    let last: SendResult | undefined;
    try {
      const r = await drain(idbOutboxStore(), id, async (c, f) => (last = await sendChange(c, f)), Date.now, (_c, text) => {
        setNotes((n) => { const next = [{ at: new Date().toISOString(), text }, ...n].slice(0, 20); void setMeta(`notes:${id}`, next); return next; });
      }, { ignoreBackoff: now, onSent: (c) => {
        const done = { ...c, sentAt: Date.now() };
        if (c.type.startsWith('nameplate.')) setNameplateSent((s) => [...s, done]); else setSent((s) => [...s, done]);
      } });
      if (r.sent > 0) { await contact(); void refresh(); }
      if (r.stoppedBy === 'retry') setOnline(false);
      if (r.stoppedBy === 'serverError') await contact(); // there is signal; the server failed
      if (r.stoppedBy === 'signedOut' && last?.kind === 'signedOut') await ended(last);
      if (r.stoppedBy === 'otherUser') confirmed.current = false; // someone else signed in meanwhile: check again next time
      if (r.stoppedBy === 'paused') { setPaused(true); await contact(); } // there is signal; the changes wait for the renewal
      else if (r.sent > 0) setPaused(false);
    } finally {
      draining.current = false;
      await reloadQueue();
    }
  }, [contact, ended, ensureUser, refresh, reloadQueue]);

  // Start: who is signed in (with signal) or who used this phone last (without).
  useEffect(() => {
    void registerTechWorker();
    void keepData(); // ask the browser not to clear the saved jobs and waiting changes
    (async () => {
      try {
        // Names the person this phone last had, from the first request (confirmUser's own /auth/me names nobody).
        setTechUser(await getMeta<string>('userId'));
        // Records who is signed in before anything else (wiping someone else's copy), even if this goes on to the full app.
        const { me } = await confirmUser(identity);
        setTechUser(me.userId);
        confirmed.current = true;
        rememberSubscription(me.subscription); rememberSupport(me); rememberMaps(!!me.mapsOn);
        if (!me.employeeId || localStorage.getItem(MODE_KEY) === 'full') { window.location.replace('/'); return; }
        user.current = me.userId; setUserId(me.userId); setFullName(me.fullName);
        await contact();
        const cached = await loadBundle(me.userId);
        if (cached) setBundle(cached.data);
        if (me.mapsOn) setMap((await loadMap(me.userId))?.data);
        setNotes((await getMeta<Note[]>(`notes:${me.userId}`)) ?? []);
        setReadings(await savedReadings(me.userId, getMeta));
        await reloadQueue();
        setPhase('ready');
        await refresh();
        await drainNow(true);
      } catch (e) {
        if (e instanceof SignedOut && !e.revoked) { if (e.passwordExpired) markPasswordExpired(); window.location.replace('/login?next=%2Ftech%2F'); return; }
        const id = await getMeta<string>('userId');
        user.current = id; setUserId(id); setFullName(await getMeta<string>('fullName') ?? undefined);
        if (e instanceof SignedOut) { await revoked(); return; }
        setOnline(false);
        setSubscription((await getMeta<Subscription>('subscription')) ?? undefined);
        if (!id) { setPhase('noCopy'); return; }
        await reloadQueue();
        if (Date.now() - ((await getMeta<number>('lastContactAt')) ?? 0) > LOCK_AFTER_MS) { setPhase('locked'); return; }
        const cached = await loadBundle(id);
        if (!cached) { setPhase('noCopy'); return; }
        setBundle(cached.data); setPlaces((await loadPlaces(id))?.data); setStock((await loadStock(id))?.data); setLastRefresh(cached.savedAt);
        // Maps as the server last said (an older app's stored user has no flag: off until the next sync), with the map kept on the phone.
        const on = await storedMapsOn({ getMeta });
        mapsOnRef.current = on; setMapsOn(on);
        if (on) setMap((await loadMap(id))?.data);
        setNotes((await getMeta<Note[]>(`notes:${id}`)) ?? []);
        setReadings(await savedReadings(id, getMeta));
        setPhase('ready');
      }
    })();
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  // Keep sending and refreshing while the view is open; try at once when the phone says the signal is back.
  useEffect(() => {
    if (phase !== 'ready') return;
    const send = window.setInterval(() => { void drainNow(); }, DRAIN_EVERY_MS);
    const fresh = window.setInterval(() => { void refreshOnTimer(); }, REFRESH_EVERY_MS);
    const back = () => { void drainNow(true); void refresh(); };
    const gone = () => setOnline(false); // the phone lost its network: show "Offline" and hide the full-app links at once
    window.addEventListener('online', back);
    window.addEventListener('offline', gone);
    return () => { window.clearInterval(send); window.clearInterval(fresh); window.removeEventListener('online', back); window.removeEventListener('offline', gone); };
  }, [phase, drainNow, refresh, refreshOnTimer]);

  const addAll = useCallback<TechState['addAll']>(async (items) => {
    const id = user.current;
    if (!id) return;
    // Shadow sync (0.45.0): refused at once, with nothing queued, because the server would never accept it.
    const refused = shadowRefusal(subscription);
    if (refused) { notifications.show({ color: 'orange', message: i18n.t(refused) }); return; }
    for (const { file, ...change } of items) {
      const clientId = crypto.randomUUID();
      await enqueue({ clientId, userId: id, at: new Date().toISOString(), ...change, fileKey: file ? clientId : undefined,
        payload: file ? { ...(change.payload as object), fileName: file.fileName } : change.payload }, file?.blob);
    }
    await reloadQueue();
    void drainNow(true);
  }, [drainNow, reloadQueue, subscription]);
  const add = useCallback<TechState['add']>((change, file) => addAll([{ ...change, file }]), [addAll]);

  const retry = useCallback(async (c: QueuedChange, force = false) => {
    const store = idbOutboxStore();
    await store.put(retryNow(c, force, crypto.randomUUID())); // same place, same photo (fileKey), new id
    await store.remove(c.clientId);
    await reloadQueue();
    void drainNow(true);
  }, [drainNow, reloadQueue]);

  const discard = useCallback(async (c: QueuedChange) => {
    const store = idbOutboxStore();
    await store.remove(c.clientId);
    if (c.fileKey) await store.removeFile(c.fileKey);
    await reloadQueue();
  }, [reloadQueue]);

  const signOut = useCallback(async () => {
    try { await logout(); } catch (e) { if (!(e instanceof SignedOut)) return false; }
    await forgetUser(identity);
    setTechUser(undefined);
    window.location.replace('/login?next=%2Ftech%2F');
    return true;
  }, []);

  // Nothing waiting, nothing paused.
  useEffect(() => { if (queue.length === 0) setPaused(false); }, [queue.length]);

  const sent = useMemo(() => stillShown(sentRaw, fetchedAt), [sentRaw, fetchedAt]);
  const nameplate = useMemo(() => phoneReadings(readings, queue, stillShown(nameplateSent, readingsAt)), [readings, queue, nameplateSent, readingsAt]);

  // While a reading is being read, ask about it every few seconds (a timer's call, not the person's use).
  const beingRead = nameplate.some((r) => r.state === 'working');
  useEffect(() => {
    if (phase !== 'ready' || !online || !beingRead) return;
    const poll = window.setInterval(() => { void syncNameplates(true); }, POLL_MS);
    return () => window.clearInterval(poll);
  }, [phase, online, beingRead, syncNameplates]);

  const value = useMemo<TechState>(() => ({ phase, userId, fullName, bundle, places, stock, mapsOn, map, mapFailed, queue, sent, online, lastRefresh, notes, busy, problem, subscription, support, supportVisits, paused, nameplate, refresh, drainNow, add, addAll, retry, discard, signOut }),
    [phase, userId, fullName, bundle, places, stock, mapsOn, map, mapFailed, queue, sent, online, lastRefresh, notes, busy, problem, subscription, support, supportVisits, paused, nameplate, refresh, drainNow, add, addAll, retry, discard, signOut]);
  return <Ctx.Provider value={value}>{children}</Ctx.Provider>;
}

/** Opens the database early so the first screen doesn't wait for it. */
export const warmUp = () => { void techDb(); };
