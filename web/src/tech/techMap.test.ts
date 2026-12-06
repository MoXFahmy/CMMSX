import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import dayjs from 'dayjs';
import { afterEach, describe, expect, it, vi } from 'vitest';
import i18n from '@/i18n';
import { distanceM, type LatLng } from '@/map/geo';
import { fixFromCoords, type Fix, type FixOptions } from '@/map/gps';
import type { TechJob, TechMapData, TechMapJob, TechPlaces } from './types';
import {
  checkInShown, directionsUrl, distanceLabel, fixReason, jobChainage, jobsForChip, loadFailedKey, located, mapViewShows, measureFix, nearestFirst,
  notOnMapText, openDirections, openTheNearest, positionWords, pressCheckIn, reportFromState, reportPlace, roundOrder, roundStops, shownPosition,
  spotFields, suggestionsAt,
} from './techMap';

/**
 * 0.42.0 (§6): the phone's map, pure: which jobs show for a chip, nearest first, the walking order, directions, what to suggest at a
 * long-pressed spot, and why there is no position. The fix used for Nearest and the walking order is only an argument here: nothing
 * of it is queued. Every text of the word table used is also checked in Arabic.
 */
const en = i18n.getFixedT('en');
const ar = i18n.getFixedT('ar');
const now = dayjs('2026-12-06T10:00:00');

/** The shared case: from (30.0, 31.0) over A (30.0, 31.002), B (30.0, 31.010), C (30.0, 31.005) → A, C, B. */
const from: LatLng = { lat: 30.0, lng: 31.0 };
const A: LatLng = { lat: 30.0, lng: 31.002 };
const B: LatLng = { lat: 30.0, lng: 31.010 };
const C: LatLng = { lat: 30.0, lng: 31.005 };

const job = (id: string, over: Partial<TechJob> = {}): TechJob => ({
  id, number: `WO-${id}`, title: id, type: 'Corrective', priority: 'Medium', status: 'Open', siteId: 's1', dueDate: '2026-12-06',
  roundAssets: [], tasks: [], plannedParts: [], files: [], comments: [], myLabor: [], ...over,
} as unknown as TechJob);
const row = (id: string, p: LatLng | null, extra: { fromKm?: number; toKm?: number; linear?: boolean } = {}): TechMapJob =>
  [id, p?.lat ?? null, p?.lng ?? null, p ? 3 : null, extra.fromKm ?? null, extra.toKm ?? null, extra.linear ?? false];
const map = (over: Partial<TechMapData> = {}): TechMapData => ({
  styleUrl: 'https://tiles.example/style.json', checkIn: { on: true, radiusM: 200 }, can: { assetPosition: true, locationPosition: true, checkIn: true },
  jobs: [], roundAssets: [], assets: [], locations: [], sites: [], lines: [], checkIns: [], ...over,
});

afterEach(() => { vi.unstubAllGlobals(); });

describe('the map chips', () => {
  const jobs = [job('A'), job('N'), job('M'), job('L', { dueDate: '2027-02-01' })];
  const m = map({ jobs: [row('A', A), row('N', null), row('L', B)] });

  it('a job with no point (or none in the answer yet) is not on the map, and is named under it', () => {
    const r = jobsForChip(jobs, m, 'all', now);
    expect(r.onMap.map((x) => x.job.id)).toEqual(['A', 'L']);
    expect(r.onMap[0].point).toEqual(A);
    expect(r.notOnMap.map((j) => j.id)).toEqual(['N', 'M']);
    expect(notOnMapText(r.notOnMap, en)).toBe('Not on the map: WO-N, WO-M');
    expect(notOnMapText(r.notOnMap, ar)).toBe('غير ظاهر على الخريطة: WO-N، WO-M');
    expect(notOnMapText([], en)).toBeNull();
  });

  it('shows only the chip\'s jobs, on the map and under it', () => {
    const r = jobsForChip(jobs, m, 'today', now);
    expect(r.onMap.map((x) => x.job.id)).toEqual(['A']);
    expect(r.notOnMap.map((j) => j.id)).toEqual(['N', 'M']);
  });

  it('puts every job off the map before the map has loaded', () => {
    expect(jobsForChip(jobs, undefined, 'all', now).notOnMap).toHaveLength(4);
  });

  it('names the chips and the switch as the word table has them', () => {
    expect([en('map.today'), en('map.thisWeek'), en('techMap.allMyJobs')]).toEqual(['Today', 'This week', 'All my jobs']);
    expect([ar('map.today'), ar('map.thisWeek'), ar('techMap.allMyJobs')]).toEqual(['اليوم', 'هذا الأسبوع', 'كل أعمالي']);
    expect([en('techMap.list'), en('map.title')]).toEqual(['List', 'Map']);
    expect([ar('techMap.list'), ar('map.title')]).toEqual(['قائمة', 'الخريطة']);
  });
});

describe('nearest first', () => {
  const jobs = [job('B'), job('N'), job('C'), job('A')];
  const m = map({ jobs: [row('B', B), row('N', null), row('C', C), row('A', A)] });

  it('orders the jobs from where the technician stands: A, C, B, then the ones without a point', () => {
    expect(nearestFirst(located(jobs, m), from).map((x) => x.job.id)).toEqual(['A', 'C', 'B', 'N']);
  });

  it('opens the nearest job, and nothing when no job has a point', () => {
    expect(openTheNearest(located(jobs, m), from)?.job.id).toBe('A');
    expect(openTheNearest(located([job('N')], m), from)).toBeNull();
  });

  it('shows distances for people: metres rounded to 10 under 1 km, else km with 1 decimal', () => {
    expect(distanceM(from, { lat: 30.0009, lng: 31.0 })).toBeCloseTo(100.08, 1);
    expect(distanceLabel(distanceM(from, { lat: 30.0009, lng: 31.0 }), en)).toBe('100 m');
    expect(distanceLabel(distanceM(from, B), en)).toBe('960 m');
    expect(distanceLabel(1549, en)).toBe('1.5 km');
    expect(distanceLabel(distanceM(from, B), ar)).toBe('960 م');
    expect(distanceLabel(1549, ar)).toBe('1.5 كم');
  });
});

describe('the walking order of a round', () => {
  const round = job('R', { roundAssets: [{ id: 'B', assetNumber: 'P-B', name: 'B' }, { id: 'C', assetNumber: 'P-C', name: 'C' }, { id: 'A', assetNumber: 'P-A', name: 'A' }, { id: 'X', assetNumber: 'P-X', name: 'X' }] });
  const m = map({ roundAssets: [['R', 'B', B.lat, B.lng, 3], ['R', 'C', C.lat, C.lng, 3], ['R', 'A', A.lat, A.lng, 3], ['R', 'X', null, null, null], ['Q', 'A', 1, 1, 3]] });

  it('takes the round\'s stops in sequence with their points', () => {
    const stops = roundStops(round, m);
    expect(stops.map((s) => [s.id, s.sequence])).toEqual([['B', 0], ['C', 1], ['A', 2], ['X', 3]]);
    expect(stops[2].point).toEqual(A);
    expect(stops[3].point).toBeNull();
    expect(roundStops(round, undefined).every((s) => s.point === null)).toBe(true);
  });

  it('walks nearest-neighbour from the fix, the stops without a point after, with each hop and the total', () => {
    const r = roundOrder(roundStops(round, m), from);
    expect(r.order.map((s) => s.id)).toEqual(['A', 'C', 'B', 'X']);
    expect(r.hops).toHaveLength(3);
    [distanceM(from, A), distanceM(A, C), distanceM(C, B)].forEach((h, i) => expect(r.hops[i]).toBeCloseTo(h, 2));
    expect(r.totalM).toBeCloseTo(962.98, 1);
    expect(en('techMap.total', { d: distanceLabel(r.totalM, en) })).toBe('Total 960 m');
    expect(ar('techMap.total', { d: distanceLabel(r.totalM, ar) })).toBe('الإجمالي 960 م');
  });
});

describe('directions', () => {
  it('asks Google Maps for the way to the point', () => {
    expect(directionsUrl(30.0444, 31.2357)).toBe('https://www.google.com/maps/dir/?api=1&destination=30.0444,31.2357');
  });

  it('opens it outside the app, without handing over this page', () => {
    const open = vi.fn();
    vi.stubGlobal('window', { open });
    openDirections(30.0444, 31.2357);
    expect(open).toHaveBeenCalledWith('https://www.google.com/maps/dir/?api=1&destination=30.0444,31.2357', '_blank', 'noopener');
  });
});

describe('report from the map', () => {
  const places: TechPlaces = {
    sites: [{ id: 's1', name: 'Plant' }, { id: 's2', name: 'Yard' }],
    assets: ['a50', 'a90', 'a100', 'a150'].map((id) => ({ id, assetNumber: `P-${id}`, name: `Pump ${id}`, siteId: 's1' })),
    locations: [{ id: 'l400', name: 'Hall', siteId: 's1' }, { id: 'l600', name: 'Yard', siteId: 's2' }],
    meters: [],
  };
  // 1° of latitude is 111,194.93 m: 0.00045° ≈ 50 m, 0.00081° ≈ 90 m, 0.0009° = 100.08 m, 0.00135° ≈ 150 m.
  const m = map({
    assets: [['a150', 30.00135, 31.0, false], ['a90', 30.00081, 31.0, false], ['a100', 30.0009, 31.0, false], ['a50', 30.00045, 31.0, false], ['ghost', 30.0001, 31.0, false]],
    locations: [['l600', 30.0054, 31.0], ['l400', 30.0036, 31.0]],
    sites: [['s1', 30.1, 31.0], ['s2', 30.0, 31.05]],
  });

  it('suggests the assets with a position of their own within 100 m, nearest first, and the nearest location within 500 m', () => {
    const s = suggestionsAt(from, m, places);
    expect(s.assets.map((a) => a.id)).toEqual(['a50', 'a90']);
    expect(s.assets[0]).toMatchObject({ assetNumber: 'P-a50', name: 'Pump a50', siteId: 's1' });
    expect(s.location).toMatchObject({ id: 'l400', name: 'Hall', siteId: 's1' });
    expect(suggestionsAt({ lat: 30.0, lng: 31.1 }, m, places)).toMatchObject({ assets: [], location: null });
  });

  it('suggests at most 5 assets', () => {
    const many = Array.from({ length: 7 }, (_, i) => ({ id: `n${i}`, assetNumber: `N-${i}`, name: `N ${i}`, siteId: 's1' }));
    const near = map({ assets: many.map((a, i) => [a.id, 30.0 + (7 - i) * 0.0001, 31.0, false] as [string, number, number, boolean]) });
    expect(suggestionsAt(from, near, { ...places, assets: many }).assets.map((a) => a.id)).toEqual(['n6', 'n5', 'n4', 'n3', 'n2']);
  });

  it('takes the nearest of my sites with a position, else my only site', () => {
    expect(suggestionsAt(from, m, places).siteId).toBe('s2');
    expect(suggestionsAt(from, map(), { ...places, sites: [{ id: 's1', name: 'Plant' }] }).siteId).toBe('s1');
    expect(suggestionsAt(from, map(), places).siteId).toBeNull();
  });

  it('sends a request with the picked asset, or the picked location; with neither it asks for one', () => {
    expect(reportPlace({ asset: { id: 'a50', siteId: 's1' }, location: { id: 'l400', siteId: 's1' } })).toEqual({ kind: 'asset', siteId: 's1', assetId: 'a50', locationId: null });
    expect(reportPlace({ location: { id: 'l400', siteId: 's1' } })).toEqual({ kind: 'location', siteId: 's1', assetId: null, locationId: 'l400' });
    expect(reportPlace({})).toBeNull();
    expect(en('map.pickNear')).toBe('Pick an asset or location near the spot.');
    expect(ar('map.pickNear')).toBe('اختر أصلاً أو مكاناً قريباً من النقطة.');
  });

  it('keeps the spot and the chainage on the new request or work order, or nothing when there is neither', () => {
    expect(spotFields({ spot: null, from: '', to: '' })).toEqual({});
    expect(spotFields({ spot: { lat: 30.04444449, lng: 31.2357 }, from: '', to: '' })).toEqual({ latitude: 30.044444, longitude: 31.2357, chainageFromKm: null, chainageToKm: null });
    expect(spotFields({ spot: null, from: 7.25, to: 7.5004 })).toEqual({ latitude: null, longitude: null, chainageFromKm: 7.25, chainageToKm: 7.5 });
  });
});

describe('why there is no position', () => {
  const browser = 'Mozilla/5.0 (Linux; Android 14; wv)';
  const shell = (v: string) => `Mozilla/5.0 (Linux; Android 14; wv) 4CCMMS-Android/${v}`;

  it('says the reason: permission refused, no signal, timed out', () => {
    expect(fixReason({ ok: false, reason: 'denied' }, browser, en)).toBe('Position unavailable: permission refused');
    expect(fixReason({ ok: false, reason: 'unavailable' }, shell('0.42.0'), en)).toBe('Position unavailable: no signal');
    expect(fixReason({ ok: false, reason: 'timeout' }, browser, en)).toBe('Position unavailable: timed out');
    expect(fixReason({ ok: false, reason: 'denied' }, browser, ar)).toBe('الموقع غير متاح: رُفض إذن الموقع');
    expect(fixReason({ ok: false, reason: 'unavailable' }, browser, ar)).toBe('الموقع غير متاح: لا توجد إشارة');
    expect(fixReason({ ok: false, reason: 'timeout' }, browser, ar)).toBe('الموقع غير متاح: انتهت المهلة');
  });

  it('asks an app older than 0.42.0 to update, without the map step the phone lacks', () => {
    expect(fixReason({ ok: false, reason: 'denied' }, shell('0.41.0'), en)).toBe('Update the app to use your position.');
    expect(fixReason({ ok: false, reason: 'oldApp' }, shell('0.41.0'), ar)).toBe('حدّث التطبيق لاستخدام موقعك.');
    expect(fixReason({ ok: false, reason: 'oldApp' }, browser, en)).toBe('Update the app to use your position.');
  });

  it('never tells the phone to pick on the map (final review F3)', () => {
    expect(fixReason({ ok: false, reason: 'tooRough', accuracyM: 140 }, shell('0.42.0'), en)).toBe('Your position is too rough (140 m). Try outside.');
    expect(fixReason({ ok: false, reason: 'tooRough', accuracyM: 140 }, shell('0.42.0'), ar)).toBe('دقة موقعك 140 م فقط. جرّب في مكان مفتوح.');
    expect(fixReason({ ok: false, reason: 'approximate', accuracyM: 2000 }, shell('0.42.0'), en)).toBe("Allow precise location for CMX in your phone's settings.");
    expect(fixReason({ ok: false, reason: 'approximate', accuracyM: 2000 }, shell('0.42.0'), ar)).toBe('اسمح لـ CMX بالموقع الدقيق من إعدادات الهاتف.');
    for (const reason of ['tooRough', 'approximate', 'oldApp', 'denied'] as const)
      expect(fixReason({ ok: false, reason, accuracyM: 500 }, shell('0.42.0'), en)).not.toMatch(/map/i);
  });

  it('no phone file uses the web words that end with "pick on the map"', () => {
    const files = import.meta.glob('./**/*.{ts,tsx}', { query: '?raw', import: 'default', eager: true }) as Record<string, string>;
    const phone = Object.entries(files).filter(([f]) => !/\.test\.tsx?$/.test(f));
    expect(phone.length).toBeGreaterThan(10);
    for (const [file, text] of phone) expect([file, /map\.(gpsTooRough|preciseLocation|updateApp)\b/.test(text)]).toEqual([file, false]);
  });

  it('has nothing to say about a good fix', () => {
    expect(fixReason({ ok: true, lat: 30, lng: 31, accuracyM: 8, rough: false }, browser, en)).toBeNull();
  });
});

describe('the job page', () => {
  it('says where along the line the job is', () => {
    const m = map({ jobs: [row('P', A, { fromKm: 7.25, linear: true }), row('S', A, { fromKm: 3.1, toKm: 3.4, linear: true }), row('N', A)] });
    expect(jobChainage('P', m, en)).toBe('At 7.250 km');
    expect(jobChainage('P', m, ar)).toBe('عند 7.250 كم');
    expect(jobChainage('S', m, en)).toBe('3.100–3.400 km (300 m)');
    expect(jobChainage('S', m, ar)).toBe('3.100–3.400 كم (300 م)');
    expect(jobChainage('N', m, en)).toBeNull();
    expect(jobChainage('P', undefined, en)).toBeNull();
  });

  it('shows the latest check-in: the server\'s, or the one just pressed, measured on the phone', () => {
    const m = map({ jobs: [row('w1', from)], checkIns: [['w1', '2026-12-06T07:00:00Z', 42.4, true], ['w2', '2026-12-06T09:00:00Z', 5, true]] });
    expect(checkInShown('w1', m, [])).toEqual({ at: '2026-12-06T07:00:00Z', distanceM: 42 });
    const pressed = { type: 'checkin.add', workOrderId: 'w1', at: '2026-12-06T08:00:00Z', payload: { latitude: 30.0009, longitude: 31.0, accuracyM: 5 } };
    expect(checkInShown('w1', m, [pressed])).toEqual({ at: '2026-12-06T08:00:00Z', distanceM: 100 });
    expect(checkInShown('w1', m, [{ ...pressed, at: '2026-12-06T06:00:00Z' }])).toEqual({ at: '2026-12-06T07:00:00Z', distanceM: 42 });
    expect(checkInShown('w3', m, [pressed])).toBeNull();
    expect(en('map.checkedIn', { time: '10:00', n: 100 })).toBe('Checked in 10:00 · 100 m from the job');
    expect(ar('map.checkedIn', { time: '10:00', n: 100 })).toBe('سُجّل الحضور 10:00 · على بُعد 100 م من العمل');
  });

  it('says check-in records only a distance, once, when pressed', () => {
    expect(en('techMap.checkInPrivacy')).toBe('Records only how far you are from the job, once, when you press. CMX never follows your position.');
    expect(ar('techMap.checkInPrivacy')).toBe('يسجّل فقط بُعدك عن العمل، مرة واحدة، عند الضغط. لا يتتبّع CMX موقعك أبداً.');
  });
});

describe('an asset\'s or location\'s position', () => {
  const m = map({ assets: [['a1', 30.1, 31.1, false]], locations: [['l1', 30.2, 31.2]] });
  const set = (kind: string, id: string, at: string) => ({ type: 'position.set', at, payload: { kind, id, latitude: 30.3, longitude: 31.3, accuracyM: 9 } });

  it('shows its own position from the map, or the phone\'s one just set', () => {
    expect(shownPosition('asset', 'a1', m, [])).toEqual({ lat: 30.1, lng: 31.1 });
    expect(shownPosition('location', 'l1', m, [])).toEqual({ lat: 30.2, lng: 31.2 });
    expect(shownPosition('asset', 'a2', m, [])).toBeNull();
    expect(shownPosition('asset', 'a1', m, [set('location', 'a1', 'x'), set('asset', 'a1', '2026-12-06T08:00:00Z'), set('asset', 'a9', 'y')]))
      .toEqual({ lat: 30.3, lng: 31.3, at: '2026-12-06T08:00:00Z', accuracyM: 9 });
  });

  it('asks before replacing one, in English and Arabic', () => {
    expect([en('techMap.setMyPosition'), en('techMap.replacePosition'), en('techMap.replace')]).toEqual(['Set to my position', 'Replace the saved position?', 'Replace']);
    expect([ar('techMap.setMyPosition'), ar('techMap.replacePosition'), ar('techMap.replace')]).toEqual(['اضبط على موقعي', 'استبدال الموقع المحفوظ؟', 'استبدال']);
  });

  it('says how it was set: its own is Exact; the phone\'s gives its accuracy and day, with the rough note at 50 m or worse', () => {
    const day = (iso: string) => iso.slice(0, 10);
    expect(positionWords(null, en, day)).toBeNull();
    expect(positionWords({ lat: 30, lng: 31 }, en, day)).toEqual({ line: 'Exact', rough: null });
    expect(positionWords({ lat: 30, lng: 31 }, ar, day)).toEqual({ line: 'دقيق', rough: null });
    const phone = { lat: 30, lng: 31, at: '2026-12-06T08:00:00Z', accuracyM: 9 };
    expect(positionWords(phone, en, day)).toEqual({ line: 'Exact · from the phone, ±9 m, 2026-12-06', rough: null });
    expect(positionWords(phone, ar, day)).toEqual({ line: 'دقيق · من الهاتف، ±9 م، 2026-12-06', rough: null });
    expect(positionWords({ ...phone, accuracyM: 60 }, en, day)?.rough).toBe('Rough position (±60 m)');
    expect(positionWords({ ...phone, accuracyM: 60 }, ar, day)?.rough).toBe('موقع تقريبي (±60 م)');
  });
});

describe('the buttons and hints', () => {
  it('read the same in English and Arabic as the design says', () => {
    const keys = ['techMap.nearestFirst', 'techMap.openNearest', 'techMap.holdToReport', 'techMap.walkingOrder', 'techMap.directions', 'techMap.checkIn',
      'map.report', 'map.newRequest', 'map.nothingNear'];
    expect(keys.map((k) => en(k))).toEqual(['Nearest first', 'Open the nearest', 'Press and hold on the map to report a problem there.', 'Walking order',
      'Directions', 'Check in', 'Report a problem here', 'New request', 'Nothing on record near this spot. Pick the place on the form.']);
    expect(keys.map((k) => ar(k))).toEqual(['الأقرب أولاً', 'افتح الأقرب', 'اضغط مطولاً على الخريطة للإبلاغ عن مشكلة هناك.', 'ترتيب المرور',
      'الاتجاهات', 'تسجيل الحضور', 'أبلغ عن مشكلة هنا', 'طلب جديد', 'لا يوجد شيء مسجّل قرب هذا الموضع. اختر المكان في النموذج.']);
  });
});

describe('the first map open', () => {
  it('needs a connection once; offline it says the jobs list still works', () => {
    expect(loadFailedKey(false)).toBe('techMap.connectOnce');
    expect(loadFailedKey(true)).toBe('map.loadFailed');
    expect(en(loadFailedKey(false))).toBe('Connect once to load the map. Your jobs list works offline.');
    expect(ar(loadFailedKey(false))).toBe('اتصل بالإنترنت مرة واحدة لتحميل الخريطة. قائمة أعمالك تعمل دون اتصال.');
  });
});

/** A phone whose reading has this accuracy, answering as getFix does with the options it is asked with. */
const phoneAt = (accuracy: number, at: LatLng = { lat: 30.0, lng: 31.01 }) =>
  (o?: FixOptions): Promise<Fix> => Promise.resolve(fixFromCoords({ latitude: at.lat, longitude: at.lng, accuracy }, o));
const refused = (reason: 'denied' | 'unavailable' | 'timeout' | 'oldApp') => (): Promise<Fix> => Promise.resolve({ ok: false, reason });
const CHROME = 'Mozilla/5.0 Chrome';

describe('a fix that only measures distances (Check in, Nearest first, Walking order)', () => {
  it('keeps a rough or approximate reading with its whole-metre accuracy, so the jobs still sort from it', async () => {
    expect(await measureFix({ getFix: phoneAt(150), userAgent: CHROME, t: en })).toEqual({ fix: { lat: 30.0, lng: 31.01, accuracyM: 150 } });
    expect(await measureFix({ getFix: phoneAt(2000), userAgent: CHROME, t: en })).toEqual({ fix: { lat: 30.0, lng: 31.01, accuracyM: 2000 } });
    const m = await measureFix({ getFix: phoneAt(600, from), userAgent: CHROME, t: en });
    if (!('fix' in m)) throw new Error('no fix');
    expect(nearestFirst([{ id: 'B', point: B }, { id: 'A', point: A }, { id: 'C', point: C }], m.fix).map((x) => x.id)).toEqual(['A', 'C', 'B']);
  });

  it('says why only for refused permission, no signal, a timeout or an old app', async () => {
    expect(await measureFix({ getFix: refused('denied'), userAgent: CHROME, t: en })).toEqual({ why: 'Position unavailable: permission refused' });
    expect(await measureFix({ getFix: refused('unavailable'), userAgent: CHROME, t: ar })).toEqual({ why: 'الموقع غير متاح: لا توجد إشارة' });
    expect(await measureFix({ getFix: refused('timeout'), userAgent: CHROME, t: en })).toEqual({ why: 'Position unavailable: timed out' });
    expect(await measureFix({ getFix: refused('oldApp'), userAgent: 'Mozilla/5.0 (Linux; Android 14; wv) 4CCMMS-Android/0.41.0', t: en }))
      .toEqual({ why: 'Update the app to use your position.' });
  });
});

describe('Check in', () => {
  it('queues the check-in whatever the accuracy: 150 m and an approximate 2,000 m are sent with it (the server judges "near")', async () => {
    for (const accuracy of [150, 2000]) {
      const add = vi.fn(() => Promise.resolve());
      expect(await pressCheckIn('w1', { getFix: phoneAt(accuracy), userAgent: CHROME, t: en, add })).toBeNull();
      expect(add).toHaveBeenCalledWith({ type: 'checkin.add', workOrderId: 'w1', payload: { latitude: 30.0, longitude: 31.01, accuracyM: accuracy } });
    }
  });

  it('queues nothing without a fix, and says why', async () => {
    const add = vi.fn(() => Promise.resolve());
    expect(await pressCheckIn('w1', { getFix: refused('denied'), userAgent: CHROME, t: en, add })).toBe('Position unavailable: permission refused');
    expect(add).not.toHaveBeenCalled();
  });
});

describe('a report from the map, opened once', () => {
  it('reads the spot from the page\'s history state, and nothing else', () => {
    expect(reportFromState({ report: { lat: 30.1, lng: 31.2 } })).toEqual({ lat: 30.1, lng: 31.2 });
    expect(reportFromState(null)).toBeNull();
    expect(reportFromState({})).toBeNull();
    expect(reportFromState({ report: { lat: '30', lng: 31 } })).toBeNull();
  });

  it('clears that state on the place page, so Back does not open the request again', () => {
    const page = readFileSync(fileURLToPath(new URL('./PlacePage.tsx', import.meta.url)), 'utf8');
    expect(page).toContain('reportFromState(');
    expect(page).toMatch(/navigate\(here\.pathname, \{ replace: true, state: null \}\)/);
  });
});

describe('the map view before it has a map', () => {
  const m = {} as TechMapData;
  it('shows the map once one is kept, whatever else', () => {
    expect(mapViewShows({ map: m, online: false, failed: true, busy: false })).toBe('map');
  });

  it('offline with none kept, asks to connect once', () => {
    expect(mapViewShows({ map: undefined, online: false, failed: false, busy: false })).toBe('connectOnce');
    expect(mapViewShows({ map: undefined, online: false, failed: true, busy: true })).toBe('connectOnce');
  });

  it('online, waits for the first answer, or says it could not load after a failure (and waits again while retrying)', () => {
    expect(mapViewShows({ map: undefined, online: true, failed: false, busy: false })).toBe('loading');
    expect(mapViewShows({ map: undefined, online: true, failed: false, busy: true })).toBe('loading');
    expect(mapViewShows({ map: undefined, online: true, failed: true, busy: false })).toBe('failed');
    expect(mapViewShows({ map: undefined, online: true, failed: true, busy: true })).toBe('loading');
    // Final review F8: beside Try again (the phone has no reload), the text no longer sends anyone to reload the page.
    expect([en('map.loadFailed'), en('map.tryAgain')]).toEqual(["The map couldn't load. Check your connection.", 'Try again']);
    expect([ar('map.loadFailed'), ar('map.tryAgain')]).toEqual(['تعذّر تحميل الخريطة. تحقّق من اتصالك.', 'حاول مرة أخرى']);
  });
});
