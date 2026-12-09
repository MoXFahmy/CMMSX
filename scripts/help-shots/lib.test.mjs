// The help capture library's tests (plan Task 8). No npm: `node --test scripts/help-shots/lib.test.mjs`, here in Docker and in CI's infra job.
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';
import * as lib from './lib.mjs';

const source = (rel) => readFileSync(new URL(rel, import.meta.url), 'utf8');

test('parseArgs: a version, and --only with its ids', () => {
  assert.deepEqual(lib.parseArgs(['0.43.0']), { version: '0.43.0', only: null });
  assert.deepEqual(lib.parseArgs(['0.43.0', '--only', 'tech-scan,tech-gps']), { version: '0.43.0', only: ['tech-scan', 'tech-gps'] });
  assert.deepEqual(lib.parseArgs(['0.43.0', '--only', 'tech-gps,tech-gps']), { version: '0.43.0', only: ['tech-gps'] });
});

test('parseArgs: wrong arguments are errors', () => {
  for (const argv of [[], ['0.43'], ['v0.43.0'], ['0.043.0'], ['0.43.0', '--only'], ['0.43.0', '--only', ''], ['0.43.0', '--only', 'Tech-X'],
    ['0.43.0', '--only', 'tech-x,'], ['0.43.0', '--all'], ['0.43.0', '--only', 'tech-x', 'more']]) {
    const r = lib.parseArgs(argv);
    assert.ok('error' in r, `${JSON.stringify(argv)} should be an error`);
    assert.match(r.error, /help-shots\.sh X\.Y\.Z/);
  }
});

test('fnv1a: the 32-bit FNV-1a of the UTF-8 bytes', () => {
  assert.equal(lib.fnv1a(''), 0x811c9dc5);
  assert.equal(lib.fnv1a('a'), 0xe40c292c);
  assert.equal(lib.fnv1a('foobar'), 0xbf9cf968);
});

test('splitWorkers: stable, every id in exactly one worker of its language, each list sorted', () => {
  const ids = ['tech-start-job', 'tech-scan', 'tech-gps', 'start-admin', 'tech-sign-in', 'tech-offline', 'tech-ai-fill', 'tech-cancel', 'tech-a', 'tech-b'];
  const a = lib.splitWorkers(ids, 'en');
  assert.deepEqual(Object.keys(a).sort(), ['en-1', 'en-2']);
  assert.deepEqual(lib.splitWorkers([...ids].reverse(), 'en'), a);
  assert.deepEqual([...a['en-1'], ...a['en-2']].sort(), [...ids].sort());
  for (const list of Object.values(a)) assert.deepEqual(list, [...list].sort());
  for (const id of ids) assert.ok(a[`en-${(lib.fnv1a(id) % 2) + 1}`].includes(id));
  const ar = lib.splitWorkers(ids, 'ar');
  assert.deepEqual(ar['ar-1'], a['en-1']);
  assert.deepEqual(ar['ar-2'], a['en-2']);
});

test('isMutating and MUTATING (equal to the guide format)', () => {
  assert.equal(lib.isMutating(['click', 'tech.jobs.first']), true);
  assert.equal(lib.isMutating(['goto', '/tech']), false);
  assert.equal(lib.isMutating(['open', 'tech.shell.help']), false);
  const format = source('../../web/src/help/format.ts');
  const literal = format.match(/export const MUTATING[^=]*=\s*\[([^\]]*)\]/)[1];
  assert.deepEqual([...literal.matchAll(/'([a-z]+)'/g)].map((m) => m[1]), lib.MUTATING);
});

test('waitOver (Task 15 fix): wait ends at one visible match, gone at none; gone is an action of the guide format and changes nothing', () => {
  assert.equal(lib.waitOver('wait', 1), true);
  assert.equal(lib.waitOver('wait', 0), false);
  assert.equal(lib.waitOver('wait', 2), false);
  assert.equal(lib.waitOver('gone', 0), true);
  assert.equal(lib.waitOver('gone', 1), false);
  assert.equal(lib.waitOver('gone', 2), false);
  assert.equal(lib.isMutating(['gone', 'tech.tools.return-save']), false);
  const format = source('../../web/src/help/format.ts');
  assert.match(format.match(/export const ACTIONS[^=]*=\s*\{([^}]*)\}/)[1], /\bgone: 1\b/);
  assert.match(format.match(/export const ANCHOR_ACTIONS[^=]*=[^\]]*\[([^\]]*)\]/)[1], /'gone'/);
  const capture = source('capture.mjs');
  assert.match(capture, /case 'gone': await goneFrom\(/);
});

test('guideMutates: a mutating action in any shot, or a script', () => {
  const g = (shots, script) => ({ id: 'tech-x', capture: { user: 'technician', start: '/tech', shots, ...(script ? { script } : {}) } });
  assert.equal(lib.guideMutates(g([{ id: 'a', do: [['goto', '/tech'], ['open', 'tech.shell.help']] }])), false);
  assert.equal(lib.guideMutates(g([{ id: 'a', do: [] }, { id: 'b', do: [['fill', 'x.y', 'z']] }])), true);
  assert.equal(lib.guideMutates(g([], 'scenarios/tech-x.mjs')), true);
});

test('claimCheck: two guides on one fixture are refused when either changes data', () => {
  const msg = 'tech-a and tech-b both use fixture x; a guide that changes data needs its own records.';
  assert.deepEqual(lib.claimCheck([{ guide: 'tech-a', fixtures: ['x'], mutating: true }, { guide: 'tech-b', fixtures: ['x'], mutating: true }]), [msg]);
  assert.deepEqual(lib.claimCheck([{ guide: 'tech-a', fixtures: ['x'], mutating: false }, { guide: 'tech-b', fixtures: ['x'], mutating: false }]), []);
  assert.deepEqual(lib.claimCheck([{ guide: 'tech-b', fixtures: ['x'], mutating: false }, { guide: 'tech-a', fixtures: ['x', 'x'], mutating: true }]), [msg]);
  assert.deepEqual(lib.claimCheck([{ guide: 'tech-a', fixtures: ['x'], mutating: true }, { guide: 'tech-b', fixtures: ['y'], mutating: true }]), []);
});

test('fillPath fills {name} and throws on an unknown name', () => {
  assert.equal(lib.fillPath('/tech/jobs/{job}?s={site}', { job: 'j1', site: 's2' }, 'tech-x'), '/tech/jobs/j1?s=s2');
  assert.equal(lib.fillPath('no names', {}, 'tech-x'), 'no names');
  assert.throws(() => lib.fillPath('/x/{nope}', { job: 'j1' }, 'tech-x'), { message: 'Unknown fixture {nope} in tech-x.' });
});

test('resolveText (E41): the language, then [[key]] labels from the locale', () => {
  assert.equal(lib.resolveText({ en: 'a', ar: 'ب' }, 'ar', {}, 'tech-x'), 'ب');
  assert.equal(lib.resolveText('[[priority.High]]', 'en', { priority: { High: 'High' } }, 'tech-x'), 'High');
  assert.throws(() => lib.resolveText('[[a.b.c]]', 'en', {}, 'tech-x'), { message: 'Unknown label a.b.c in tech-x.' });
  assert.throws(() => lib.resolveText('[[priority]]', 'en', { priority: { High: 'High' } }, 'tech-x'), { message: 'Unknown label priority in tech-x.' });
  assert.equal(lib.resolveText(lib.fillPath('{part} [[x]]', { part: 'P-1' }, 'tech-x'), 'en', { x: 'X' }, 'tech-x'), 'P-1 X');
  assert.equal(lib.resolveText('{email}', 'en', {}, 'tech-x'), '{email}');
});

test('boxesFor: CSS pixels to picture pixels from the crop corner (Review Focus 4)', () => {
  const phone = { x: 0, y: 0, width: 360, height: 780 };
  assert.deepEqual(lib.boxesFor({ 'tech.jobs.first': { x: 10, y: 20, width: 100, height: 40 } }, phone, 2), { 'tech.jobs.first': [20, 40, 200, 80] });
  const main = { x: 260, y: 64, width: 1020, height: 736 };
  assert.deepEqual(lib.boxesFor({ 'wo.save': { x: 300, y: 100, width: 80, height: 32 } }, main, 1), { 'wo.save': [40, 36, 80, 32] });
  const region = { x: 476, y: 176, width: 168, height: 88 };
  assert.deepEqual(lib.boxesFor({ 'wo.card': { x: 500, y: 200, width: 120, height: 40 } }, region, 1), { 'wo.card': [24, 24, 120, 40] });
  assert.deepEqual(lib.boxesFor({ 'wo.half': { x: 1200, y: 700, width: 200, height: 200 } }, main, 1), { 'wo.half': [940, 636, 80, 100] });
  assert.deepEqual(lib.boxesFor({ 'tech.x.y': { x: 10.4, y: 20.6, width: 99.5, height: 40.2 } }, phone, 2), { 'tech.x.y': [21, 41, 199, 81] });
  assert.throws(() => lib.boxesFor({ 'wo.away': { x: 10, y: 10, width: 100, height: 40 } }, main, 1), { message: 'Anchor wo.away is outside the picture.' });
});

test('freeBand, clearOfBars, scrollIntoBand: the bars that stay on the screen (picture fix 1, M3 and S13)', () => {
  // The phone: header and No-signal strip at the top (0–92), Pause / Finish bar (652–716) and tabs (716–780) at the bottom.
  const band = lib.freeBand([{ y: 0, height: 92 }, { y: 652, height: 64 }, { y: 716, height: 64 }], 780);
  assert.deepEqual(band, { top: 92, bottom: 652 });
  assert.deepEqual(lib.freeBand([], 780), { top: 0, bottom: 780 });
  // A box runs over the bottom bars: cut to the band, its x and width kept; one wholly under a bar has nothing left.
  assert.deepEqual(lib.clearOfBars({ x: 12, y: 400, width: 336, height: 360 }, band), { x: 12, y: 400, width: 336, height: 252 });
  assert.deepEqual(lib.clearOfBars({ x: 12, y: 40, width: 336, height: 100 }, band), { x: 12, y: 92, width: 336, height: 48 });
  assert.deepEqual(lib.clearOfBars({ x: 12, y: 200, width: 336, height: 40 }, band), { x: 12, y: 200, width: 336, height: 40 });
  assert.equal(lib.clearOfBars({ x: 12, y: 660, width: 336, height: 20 }, band), null);
  // Scrolling: down past the bottom bar (M3: the range line under Pause / Finish), up from under the header, none when clear.
  assert.equal(lib.scrollIntoBand({ x: 0, y: 660, width: 300, height: 20 }, band), 36);
  assert.equal(lib.scrollIntoBand({ x: 0, y: 60, width: 300, height: 20 }, band), -40);
  assert.equal(lib.scrollIntoBand({ x: 0, y: 300, width: 300, height: 20 }, band), 0);
  assert.equal(lib.scrollIntoBand({ x: 0, y: 300, width: 300, height: 20 }, band, 0), 0);
  // Taller than the band: its top just below the header, never further.
  assert.equal(lib.scrollIntoBand({ x: 0, y: 300, width: 300, height: 900 }, band), 200);
  assert.equal(lib.scrollIntoBand({ x: 0, y: -200, width: 300, height: 900 }, band), -300);
  assert.equal(lib.scrollIntoBand({ x: 0, y: 100, width: 300, height: 900 }, band), 0);
});

test('keepPlan (I2): add, keep on an equal raw sha, measure the same size, rewrite another size', () => {
  const old = { raw: 'a'.repeat(64), w: 720, h: 1560 };
  assert.equal(lib.keepPlan(undefined, old), 'add');
  assert.equal(lib.keepPlan(old, { ...old }), 'keep');
  assert.equal(lib.keepPlan(old, { ...old, raw: 'b'.repeat(64) }), 'measure');
  assert.equal(lib.keepPlan(old, { raw: 'b'.repeat(64), w: 720, h: 1500 }), 'rewrite');
  // A measured picture without a ratio (it could not be compared) rewrites; keepDecision follows keepPlan otherwise.
  assert.equal(lib.keepDecision(old, { ...old, raw: 'b'.repeat(64) }, null), 'rewrite');
  assert.equal(lib.keepDecision(old, { raw: 'b'.repeat(64), w: 720, h: 1500 }, 0), 'rewrite');
});

test('keepDecision: equal sha or < 0.2 % changed keeps the old picture', () => {
  const old = { raw: 'a'.repeat(64), w: 720, h: 1560 };
  assert.equal(lib.keepDecision(old, { ...old }, null), 'keep');
  assert.equal(lib.keepDecision(old, { ...old, raw: 'b'.repeat(64) }, 0.0019), 'keep');
  assert.equal(lib.keepDecision(old, { ...old, raw: 'b'.repeat(64) }, 0.002), 'rewrite');
  assert.equal(lib.keepDecision(old, { raw: 'b'.repeat(64), w: 720, h: 1500 }, null), 'rewrite');
  assert.equal(lib.keepDecision(old, { ...old, raw: 'b'.repeat(64) }, null), 'rewrite');
  assert.equal(lib.keepDecision(undefined, old, null), 'add');
});

test('budgetCheck: a warning above 15 MB rewritten, a stop above 40 unless allowed, over above 60 MB in all (E19)', () => {
  assert.deepEqual(lib.budgetCheck({ rewrittenMB: 16, totalMB: 10, allowChurn: false }), { warn: true, stop: false, over: false });
  assert.deepEqual(lib.budgetCheck({ rewrittenMB: 41, totalMB: 10, allowChurn: false }), { warn: true, stop: true, over: false });
  assert.deepEqual(lib.budgetCheck({ rewrittenMB: 41, totalMB: 10, allowChurn: true }), { warn: true, stop: false, over: false });
  assert.equal(lib.budgetCheck({ rewrittenMB: 0, totalMB: 59, allowChurn: false }).over, false);
  assert.equal(lib.budgetCheck({ rewrittenMB: 0, totalMB: 61, allowChurn: false }).over, true);
  assert.deepEqual(lib.budgetCheck({ rewrittenMB: 15, totalMB: 60, allowChurn: false }), { warn: false, stop: false, over: false });
  assert.equal(lib.TOTAL_BUDGET_MB, 60);
});

test('requestRule (D14): the app, the recorded map hosts, everything else aborted', () => {
  const hosts = ['https://tiles.openfreemap.org'];
  assert.equal(lib.requestRule('http://localhost:8080/api/x', hosts), 'app');
  assert.equal(lib.requestRule('http://localhost:8080/assets/index-A1.js', hosts, 'script'), 'app');
  assert.equal(lib.requestRule('https://tiles.openfreemap.org/planet/1/2/3.pbf', hosts), 'tile');
  assert.equal(lib.requestRule('https://example.com/x', hosts), 'abort');
  assert.equal(lib.requestRule('http://localhost:18089/api/x', hosts), 'abort');
  assert.equal(lib.requestRule('https://tiles.openfreemap.org.evil.test/x', hosts), 'abort');
  assert.equal(lib.requestRule('not a url', hosts), 'abort');
  // Risk 1: the phone's background download of help pictures (fetch) is refused; a picture shown on a page (img) loads.
  assert.equal(lib.requestRule('http://localhost:8080/assets/help/job-AbC1.webp', hosts, 'fetch'), 'abort');
  assert.equal(lib.requestRule('http://localhost:8080/assets/help/job-AbC1.webp', hosts, 'xhr'), 'abort');
  assert.equal(lib.requestRule('http://localhost:8080/assets/help/job-AbC1.webp', hosts, 'image'), 'app');
});

test('redact replaces every secret, every time', () => {
  const s = ['Pa55word-1Aa1!', 'other/secret+x'];
  assert.equal(lib.redact('a Pa55word-1Aa1! b Pa55word-1Aa1! c other/secret+x', s), 'a [redacted] b [redacted] c [redacted]');
  assert.equal(lib.redact(`url ?p=${encodeURIComponent('other/secret+x')}`, s), 'url ?p=[redacted]');
  assert.equal(lib.redact('nothing here', ['', undefined, 'zz']), 'nothing here');
  assert.equal(lib.redact(new Error('boom Pa55word-1Aa1!'), s), 'Error: boom [redacted]');
});

test('rgbaToY4m: the YUV4MPEG2 header and the right frame size', () => {
  const rgba = new Uint8Array([255, 255, 255, 255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 255, 255]);
  const y4m = lib.rgbaToY4m(rgba, 2, 2, 3);
  const header = 'YUV4MPEG2 W2 H2 F30:1 C420\n';
  assert.equal(y4m.subarray(0, header.length).toString('latin1'), header);
  assert.equal(y4m.length, header.length + 3 * ('FRAME\n'.length + 2 * 2 + 1 + 1));
  const frame = y4m.subarray(header.length, header.length + 6 + 6);
  assert.equal(frame.subarray(0, 6).toString('latin1'), 'FRAME\n');
  assert.deepEqual([...frame.subarray(6, 10)], [235, 16, 16, 235]); // white and black luma (BT.601, studio range)
  assert.deepEqual([...frame.subarray(10, 12)], [128, 128]); // grey: no colour
  assert.throws(() => lib.rgbaToY4m(new Uint8Array(3 * 2 * 4), 3, 2, 1), /even/);
});

test('qrFrame: the code centred on white, whole modules', () => {
  const modules = { size: 2, data: [1, 0, 0, 1] };
  const px = lib.qrFrame(modules, 20, 10);
  assert.equal(px.length, 20 * 10 * 4);
  const at = (x, y) => px[(y * 20 + x) * 4];
  assert.equal(at(0, 0), 255);
  assert.equal(at(9, 4), 0); // the first module (dark): scale 1 at 10 px high (2 modules and a 4-module margin each side)
  assert.equal(at(10, 4), 255);
  assert.equal(at(10, 5), 0);
});

test('percentile: nearest rank', () => {
  assert.equal(lib.percentile([5, 1, 4, 2, 3, 10, 9, 8, 7, 6], 50), 5);
  assert.equal(lib.percentile([5, 1, 4, 2, 3, 10, 9, 8, 7, 6], 95), 10);
  assert.equal(lib.percentile([3], 95), 3);
  assert.ok(Number.isNaN(lib.percentile([], 50)));
});

test('fixtures: the order puts what a fixture names first, and refuses unknown or circular names', () => {
  const fx = {
    'site-cai': { lookup: '/api/sites', as: 'admin', where: { code: 'CAI' }, pick: 'first', field: 'id' },
    'tech-x-wo': { create: '/api/work-orders', as: 'engineer', body: { siteId: '{site-cai}', assetId: '{asset-first}' }, then: [{ post: '/api/work-orders/{id}/assign', body: {} }], field: 'id' },
    'asset-first': { lookup: '/api/assets/lookup?siteId={site-cai}', as: 'admin', pick: 'first', field: 'id' },
    unused: { lookup: '/api/x', as: 'admin', pick: 'first', field: 'id' },
  };
  assert.deepEqual([...lib.fixtureRefs(fx['tech-x-wo'])].sort(), ['asset-first', 'site-cai']);
  assert.deepEqual(lib.fixtureOrder(fx, new Set(['tech-x-wo'])), ['site-cai', 'asset-first', 'tech-x-wo']);
  assert.throws(() => lib.fixtureOrder(fx, new Set(['nope'])), { message: 'Unknown fixture nope.' });
  assert.throws(() => lib.fixtureOrder({ a: { lookup: '/x/{b}' }, b: { lookup: '/y/{a}' } }, new Set(['a'])), /circle/);
  assert.throws(() => lib.fixtureOrder({ a: { lookup: '/x/{zz}' } }, new Set(['a'])), { message: 'Unknown fixture {zz} in a.' });
});

test('fixtures (I1): a then.put reference and a where reference are resolved first, even later in the file and not otherwise needed', () => {
  const fx = {
    'wo-x-order': {
      create: '/api/work-orders', body: { title: 'x' },
      then: [{ put: '/api/work-orders/{id}/assignee', body: { personId: '{z-tech}' } }, { post: '/api/work-orders/{id}/start', body: {} }],
    },
    'part-in-store': { lookup: '/api/parts', where: { storeId: '{z-store}', name: { en: '{z-name} bearing', ar: 'محمل {z-name}' } } },
    'z-tech': { lookup: '/api/employees', where: { code: 'T001' } },
    'z-store': { lookup: '/api/stores', where: { code: 'CAI-MAIN' } },
    'z-name': { lookup: '/api/x', field: 'code' },
  };
  assert.deepEqual([...lib.fixtureRefs(fx['wo-x-order'])], ['z-tech']);
  assert.deepEqual([...lib.fixtureRefs(fx['part-in-store'])].sort(), ['z-name', 'z-store']);
  assert.deepEqual(lib.fixtureOrder(fx, new Set(['wo-x-order'])), ['z-tech', 'wo-x-order']);
  assert.deepEqual(lib.fixtureOrder(fx, new Set(['part-in-store'])), ['z-store', 'z-name', 'part-in-store']);
  assert.deepEqual(lib.fixtureOrder(fx, new Set(['part-in-store', 'wo-x-order'])), ['z-tech', 'wo-x-order', 'z-store', 'z-name', 'part-in-store']);
  // then steps: {id} is the new record, other names are fixtures, bilingual bodies by language.
  const calls = lib.thenCalls({ then: [{ put: '/api/work-orders/{id}/assignee', body: { personId: '{z-tech}', note: { en: 'Hi', ar: 'أهلا' } } }, { post: '/api/work-orders/{id}/start' }] }, 'ar', { 'z-tech': 'p7' }, 'w1', 'wo-x-order');
  assert.deepEqual(calls, [
    { method: 'PUT', path: '/api/work-orders/w1/assignee', body: { personId: 'p7', note: 'أهلا' } },
    { method: 'POST', path: '/api/work-orders/w1/start', body: {} },
  ]);
  assert.throws(() => lib.thenCalls({ then: [{ body: {} }] }, 'en', {}, 'w1', 'f'), { message: 'Fixture f: each "then" needs "post" or "put", not both.' });
  assert.throws(() => lib.thenCalls({ then: [{ put: '/a/{nope}' }] }, 'en', {}, 'w1', 'f'), { message: 'Unknown fixture {nope} in f.' });
});

test('fixtures (Task 15): a then step may send a multipart form, its files canned and its other fields filled', () => {
  const spec = { then: [{ post: '/api/permits/{id}/issue', form: { answers: ['Yes', 'No'], note: { en: 'By {z-tech}', ar: 'من {z-tech}' }, validTo: '2026-05-12T15:00:00Z', issuer: { file: 'signature' } } }] };
  assert.deepEqual([...lib.fixtureRefs(spec)], ['z-tech']);
  const [call] = lib.thenCalls(spec, 'ar', { 'z-tech': 'p7' }, 'pm1', 'tech-x-permit');
  assert.deepEqual(call, {
    method: 'POST', path: '/api/permits/pm1/issue',
    form: { answers: '["Yes","No"]', note: 'من p7', validTo: '2026-05-12T15:00:00Z', issuer: { file: 'signature' } },
  });
  const parts = lib.multipartOf(call.form);
  assert.equal(parts.answers, '["Yes","No"]');
  assert.equal(parts.issuer.name, 'signature.png');
  assert.equal(parts.issuer.mimeType, 'image/png');
  assert.deepEqual([...parts.issuer.buffer.subarray(0, 8)], [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]);
  assert.throws(() => lib.thenCalls({ then: [{ post: '/a/{id}', body: {}, form: {} }] }, 'en', {}, 'w1', 'f'), { message: 'Fixture f: a "then" step sends a body or a form, not both.' });
  assert.throws(() => lib.thenCalls({ then: [{ post: '/a/{id}', form: { photo: { file: 'photo' } } }] }, 'en', {}, 'w1', 'f'), { message: 'Fixture f: form field photo names no known file (signature).' });
});

test('lookupValue (I1): where is filled before matching, plain and bilingual', () => {
  const parts = { items: [
    { id: 'p1', storeId: 's1', name: 'Pump bearing', nameAr: 'محمل المضخة' },
    { id: 'p2', storeId: 's2', name: 'Pump bearing', nameAr: 'محمل المضخة' },
    { id: 'p3', storeId: 's2', name: 'Fan belt', nameAr: 'سير المروحة' },
  ] };
  const values = { 'z-store': 's2', 'z-other': 's1', 'z-name': 'Pump' };
  assert.equal(lib.lookupValue(parts, { where: { storeId: '{z-store}' } }, 'en', values, 'f'), 'p2');
  assert.equal(lib.lookupValue(parts, { where: { storeId: { ne: '{z-other}' } } }, 'en', values, 'f'), 'p2');
  // A bilingual where value: each organization's language picks its side (the API answers an Arabic organization in Arabic).
  const arParts = { items: parts.items.map((p) => ({ ...p, name: p.nameAr })) };
  const bi = { where: { storeId: '{z-store}', name: { en: 'Fan belt', ar: 'سير المروحة' } } };
  assert.equal(lib.lookupValue(parts, bi, 'en', values, 'f'), 'p3');
  assert.equal(lib.lookupValue(arParts, bi, 'ar', values, 'f'), 'p3');
  assert.throws(() => lib.lookupValue(parts, bi, 'ar', values, 'f'), { message: 'Fixture f: no record matches.' });
  assert.equal(lib.lookupValue(arParts, { where: { name: { en: '{z-name} bearing', ar: 'محمل المضخة' } }, field: { en: 'name', ar: 'nameAr' } }, 'ar', values, 'f'), 'محمل المضخة');
  assert.equal(lib.lookupValue(parts, { where: { nameAr: { en: 'unused', ar: 'محمل المضخة' }, storeId: { ne: '{z-other}' } } }, 'ar', values, 'f'), 'p2');
  assert.equal(lib.lookupValue(parts, { where: { name: '{z-name} bearing' }, pick: 2 }, 'en', values, 'f'), 'p2');
  assert.equal(lib.lookupValue({ jobs: [{ id: 'j2', number: 'WO-2' }, { id: 'j1', number: 'WO-1' }] }, { in: 'jobs', sort: 'number' }, 'en', {}, 'f'), 'j1');
  assert.throws(() => lib.lookupValue(parts, { where: { storeId: '{z-nope}' } }, 'en', values, 'f'), { message: 'Unknown fixture {z-nope} in f.' });
});

test('ownFixtureProblems (M8): a guide that changes data names only its own <guide-id>-* fixtures', () => {
  const claims = [
    { guide: 'tech-close-job', fixtures: ['tech-close-job-wo', 'site-cai'], mutating: true },
    { guide: 'tech-read', fixtures: ['site-cai', 'asset-first'], mutating: false },
    { guide: 'tech-x', fixtures: ['tech-xy-wo', 'tech-x-wo', 'tech-x-wo'], mutating: true },
  ];
  assert.deepEqual(lib.ownFixtureProblems(claims), [
    'tech-close-job changes data, so it uses fixtures of its own (tech-close-job-…), not site-cai.',
    'tech-x changes data, so it uses fixtures of its own (tech-x-…), not tech-xy-wo.',
  ]);
  assert.deepEqual(lib.ownFixtureProblems([{ guide: 'tech-x', fixtures: ['tech-x-wo'], mutating: true }]), []);
});

test('fixtures: list, pick, where, sort and the bilingual field (E41)', () => {
  assert.deepEqual(lib.listOf([1, 2]), [1, 2]);
  assert.deepEqual(lib.listOf({ items: [3], total: 1 }), [3]);
  assert.deepEqual(lib.listOf({ jobs: [4] }, 'jobs'), [4]);
  assert.throws(() => lib.listOf({ x: 1 }), /not a list/);
  const list = [{ id: 'a', code: 'ALX', onHand: 0, number: 'WO-00010' }, { id: 'b', code: 'CAI', onHand: 2, number: 'WO-00002' }, { id: 'c', code: 'DXB', onHand: 5, number: 'WO-00003' }];
  assert.equal(lib.pickRecord(list, { pick: 'first' }, 'f').id, 'a');
  assert.equal(lib.pickRecord(list, { pick: 2 }, 'f').id, 'b');
  assert.equal(lib.pickRecord(list, { where: { code: 'CAI' } }, 'f').id, 'b');
  assert.equal(lib.pickRecord(list, { where: { onHand: { gt: 2 } } }, 'f').id, 'c');
  assert.equal(lib.pickRecord(list, { sort: 'number' }, 'f').id, 'b');
  assert.throws(() => lib.pickRecord(list, { where: { code: 'ZZZ' } }, 'f'), { message: 'Fixture f: no record matches.' });
  assert.throws(() => lib.pickRecord(list, { pick: 4 }, 'f'), { message: 'Fixture f: record 4 asked for, 3 found.' });
  const asset = { id: 'x', name: 'Centrifugal Pump', nameAr: 'مضخة طرد مركزي', code: 'P-1' };
  const bi = { en: 'name', ar: 'nameAr' };
  assert.equal(lib.fieldValue(asset, bi, 'ar', 'f'), 'مضخة طرد مركزي');
  assert.equal(lib.fieldValue(asset, bi, 'en', 'f'), 'Centrifugal Pump');
  assert.equal(lib.fieldValue({ ...asset, nameAr: '' }, bi, 'ar', 'f'), 'Centrifugal Pump');
  assert.equal(lib.fieldValue({ ...asset, nameAr: null }, bi, 'ar', 'f'), 'Centrifugal Pump');
  assert.equal(lib.fieldValue(asset, undefined, 'en', 'f'), 'x');
  assert.throws(() => lib.fieldValue(asset, 'missing', 'en', 'f'), { message: 'Fixture f: the record has no missing.' });
});

test('fillValue: bilingual strings by language, {name} everywhere, other values untouched', () => {
  const body = { title: { en: 'Noisy pump', ar: 'مضخة مزعجة' }, siteId: '{site}', n: 2, tags: ['{site}', { en: 'a', ar: 'ب' }], due: null, ok: true };
  assert.deepEqual(lib.fillValue(body, 'ar', { site: 's1' }, 'f'), { title: 'مضخة مزعجة', siteId: 's1', n: 2, tags: ['s1', 'ب'], due: null, ok: true });
  assert.throws(() => lib.fillValue({ a: '{x}' }, 'en', {}, 'f'), { message: 'Unknown fixture {x} in f.' });
});

test('crops: rounded out to whole CSS pixels inside the viewport, padded regions', () => {
  const vp = { width: 1280, height: 800 };
  assert.deepEqual(lib.roundCrop({ x: 259.5, y: 63.6, width: 1020.2, height: 900 }, vp), { x: 259, y: 63, width: 1021, height: 737 });
  assert.deepEqual(lib.roundCrop(lib.padRect({ x: 10, y: 10, width: 100, height: 50 }, 24), vp), { x: 0, y: 0, width: 134, height: 84 });
  assert.throws(() => lib.roundCrop({ x: 1300, y: 0, width: 10, height: 10 }, vp), /outside the screen/);
  assert.equal(lib.cropName({ id: 'a', do: [] }, 'phone'), 'page');
  assert.equal(lib.cropName({ id: 'a', do: [] }, 'desktop'), 'main');
  assert.equal(lib.cropName({ id: 'a', do: [], crop: 'region:wo.card' }, 'desktop'), 'region:wo.card');
});

test('stepAnchors: the anchors a shot must show, with their step numbers', () => {
  const guide = { id: 'tech-x', steps: [{ shot: 'list', anchor: 'tech.jobs.first' }, { shot: 'list' }, { shot: null, noShot: 'not possible here' }, { shot: 'job', anchor: 'tech.job.start' }, { shot: 'list', anchor: 'tech.jobs.first' }] };
  assert.deepEqual(lib.stepAnchors(guide, 'list'), [{ step: 1, anchor: 'tech.jobs.first' }, { step: 5, anchor: 'tech.jobs.first' }]);
  assert.deepEqual(lib.stepAnchors(guide, 'job'), [{ step: 4, anchor: 'tech.job.start' }]);
});

test('manifests: file names, sorted text, and what a run deletes', () => {
  assert.equal(lib.shotFile('phone', 'tech-x', 'list'), 'phone/tech-x/list.webp');
  const e = (f) => ({ file: f, w: 1, h: 1, scale: 1, boxes: {}, raw: 'a'.repeat(64) });
  const text = lib.manifestText({ version: '0.43.0', frozenAt: lib.FROZEN_AT, shots: { 'tech-b/x': e('phone/tech-b/x.webp'), 'tech-a/y': e('phone/tech-a/y.webp') } });
  assert.ok(text.endsWith('}\n'));
  assert.ok(text.indexOf('tech-a/y') < text.indexOf('tech-b/x'));
  assert.deepEqual(JSON.parse(text).version, '0.43.0');
  const old = { 'tech-a/y': e(''), 'tech-a/gone': e(''), 'tech-b/x': e(''), 'tech-c/z': e('') };
  const made = new Set(['tech-a/y', 'tech-b/x']);
  assert.deepEqual(lib.staleKeys(old, made, null), ['tech-a/gone', 'tech-c/z']);
  assert.deepEqual(lib.staleKeys(old, made, ['tech-a']), ['tech-a/gone']);
});

test('planLanguage (M1): a full run sweeps every unnamed file; --only removes only its own; nothing in use is deleted', () => {
  const e = (f) => ({ file: f, w: 1, h: 1, scale: 1, boxes: {}, raw: f });
  const r = (f, decision, bytes, replaces = null) => ({ entry: e(f), decision, bytes, replaces });
  const old = { 'tech-a/x': e('phone/tech-a/x.webp'), 'tech-a/gone': e('phone/tech-a/gone.webp'), 'tech-b/y': e('phone/tech-b/y.webp') };
  const onDisk = { 'phone/tech-a/x.webp': 10, 'phone/tech-a/gone.webp': 7, 'phone/tech-b/y.webp': 30, 'phone/orphan/z.webp': 5 };

  // A full run: tech-b was not captured (its guide is gone), the orphan is swept, the stale manifest key without a file is not "deleted".
  const full = lib.planLanguage({
    old: { ...old, 'tech-c/nofile': e('phone/tech-c/nofile.webp') },
    results: new Map([['tech-a/x', r('phone/tech-a/x.webp', 'keep', 10)], ['tech-d/new', r('phone/tech-d/new.webp', 'add', 20)]]),
    only: null, onDisk,
  });
  assert.deepEqual(Object.keys(full.shots).sort(), ['tech-a/x', 'tech-d/new']);
  assert.deepEqual(full.remove, ['phone/orphan/z.webp', 'phone/tech-a/gone.webp', 'phone/tech-b/y.webp']);
  assert.deepEqual([full.kept, full.added, full.rewritten, full.writtenBytes, full.totalBytes], [1, 1, 0, 20, 30]);

  // --only tech-a: tech-a/gone is stale and removed; tech-b and the orphan stay; tech-b's file counts in the total.
  const only = lib.planLanguage({ old, results: new Map([['tech-a/x', r('phone/tech-a/x.webp', 'rewrite', 15)]]), only: ['tech-a'], onDisk });
  assert.deepEqual(Object.keys(only.shots).sort(), ['tech-a/x', 'tech-b/y']);
  assert.equal(only.shots['tech-b/y'], old['tech-b/y']);
  assert.deepEqual(only.remove, ['phone/tech-a/gone.webp']);
  assert.deepEqual([only.kept, only.added, only.rewritten, only.writtenBytes, only.totalBytes], [0, 0, 1, 15, 45]);

  // A picture that moved (desktop → phone) deletes the file it moved from, unless another shot still names that file.
  const moved = lib.planLanguage({
    old: { 'tech-a/x': e('desktop/tech-a/x.webp') },
    results: new Map([['tech-a/x', r('phone/tech-a/x.webp', 'add', 12, 'desktop/tech-a/x.webp')]]),
    only: ['tech-a'], onDisk: { 'desktop/tech-a/x.webp': 9 },
  });
  assert.deepEqual(moved.remove, ['desktop/tech-a/x.webp']);
  const shared = lib.planLanguage({
    old: { 'tech-a/x': e('desktop/tech-a/x.webp'), 'tech-b/y': e('desktop/tech-a/x.webp') },
    results: new Map([['tech-a/x', r('phone/tech-a/x.webp', 'add', 12, 'desktop/tech-a/x.webp')]]),
    only: ['tech-a'], onDisk: { 'desktop/tech-a/x.webp': 9 },
  });
  assert.deepEqual(shared.remove, []);
});

test('map tiles: recorded paths, content types and the tiles a view needs', () => {
  assert.equal(lib.tilePath('https://tiles.openfreemap.org/styles/liberty'), 'tiles.openfreemap.org/styles/liberty.body');
  assert.equal(lib.tilePath('https://tiles.openfreemap.org/planet/2025/14/9614/6804.pbf?x=1'), 'tiles.openfreemap.org/planet/2025/14/9614/6804.pbf');
  assert.equal(lib.tilePath('https://tiles.openfreemap.org/fonts/Noto%20Sans%20Regular/0-255.pbf'), 'tiles.openfreemap.org/fonts/Noto%20Sans%20Regular/0-255.pbf');
  assert.equal(lib.tilePath('https://tiles.openfreemap.org/'), 'tiles.openfreemap.org/index.body');
  assert.equal(lib.tilePath('https://a.test/x/%2e%2e/y'), 'a.test/y.body'); // the URL parser has already removed the dot segments
  assert.equal(lib.tilePath('data:text/plain,x'), null);
  assert.equal(lib.tilePath('not a url'), null);
  assert.equal(lib.contentTypeFor('h/a/b.pbf', 0x1a), 'application/x-protobuf');
  assert.equal(lib.contentTypeFor('h/s/sprite@2x.png', 0x89), 'image/png');
  assert.equal(lib.contentTypeFor('h/s/sprite.json', 0x7b), 'application/json');
  assert.equal(lib.contentTypeFor('h/styles/liberty.body', 0x7b), 'application/json');
  assert.equal(lib.contentTypeFor('h/x.body', 0x00), 'application/octet-stream');
  const [x, y] = lib.lonLatToTile(31.2357, 30.0444, 14);
  assert.equal(Math.floor(x), 9613);
  assert.equal(Math.floor(y), 6757);
  const r = lib.tileRange({ lon: 31.2357, lat: 30.0444, zoom: 16, w: 1280, h: 800 }, 14, 1);
  assert.deepEqual(r, { z: 14, x0: 9612, x1: 9614, y0: 6756, y1: 6758 });
  const z = lib.fitZoom({ west: 29.9187, south: 25.2048, east: 55.2708, north: 31.2001 }, 1280, 800, 40);
  assert.ok(z > 4.5 && z < 5.5, `fit zoom ${z}`);
});

test('the capture page setup: the CSS and the storage guard (risk 1)', () => {
  for (const rule of ['transition: none', 'animation: none', 'caret-color: transparent', '.mantine-Notifications-root', '[data-help-mask]', 'scrollbar-width: none'])
    assert.ok(lib.CAPTURE_CSS.includes(rule), rule);
  class FakeStorage {
    constructor() { this.m = new Map(); }
    setItem(k, v) { this.m.set(k, String(v)); }
  }
  const ctx = { Storage: FakeStorage };
  vm.runInNewContext(lib.captureInitSource(), ctx);
  const s = new FakeStorage();
  s.setItem('cmx.help.offline.en', '{"have":1,"total":1,"bytes":1}');
  s.setItem('cmx.help.offline.ar', 'x');
  s.setItem('cmx.help.seen', '0.43.0');
  assert.deepEqual([...s.m.keys()], ['cmx.help.seen']);
});

test('the capture page setup: window.print does nothing, and page code cannot put it back (E27)', () => {
  let printed = 0;
  const win = { print() { printed += 1; } };
  vm.runInNewContext(lib.captureInitSource(), { window: win });
  win.print();
  assert.equal(printed, 0, 'the page\'s own print never runs');
  assert.throws(() => { win.print = () => { printed += 1; }; }, TypeError, 'print cannot be reassigned');
  assert.throws(() => Object.defineProperty(win, 'print', { value: () => { printed += 1; } }), TypeError, 'print cannot be redefined');
  win.print();
  assert.equal(printed, 0);
  vm.runInNewContext(lib.captureInitSource(), { window: win }); // a second run in the same frame is harmless
  vm.runInNewContext(lib.captureInitSource(), {}); // no window: nothing to do
});

test('a new browser starts in the guide language, and a language chosen later stays (M2)', () => {
  const store = () => {
    const m = new Map();
    return { m, getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => m.set(k, String(v)) };
  };
  const fresh = store();
  vm.runInNewContext(lib.languageInitSource('ar'), { localStorage: fresh });
  assert.equal(fresh.m.get('cmx.language'), 'ar');
  const switched = store();
  switched.setItem('cmx.language', 'en');
  vm.runInNewContext(lib.languageInitSource('ar'), { localStorage: switched });
  assert.equal(switched.m.get('cmx.language'), 'en', 'a language already on the device is kept');
  vm.runInNewContext(lib.languageInitSource('en'), {}); // no storage: nothing to do
  assert.throws(() => lib.languageInitSource('fr'), /unknown language fr/);
});

test('the camera tracker counts the streams a page opens and stops', async () => {
  const track = () => ({ stops: 0, stop() { this.stops += 1; } });
  const streams = [];
  const navigator = { mediaDevices: { async getUserMedia() { const s = { tracks: [track(), track()], getTracks() { return this.tracks; } }; streams.push(s); return s; } } };
  const ctx = { navigator };
  vm.runInNewContext(lib.cameraTrackerSource(), ctx);
  const state = vm.runInNewContext('__cmxCamera', ctx);
  assert.deepEqual({ ...state }, { opened: 0, live: 0, at: null });
  const s = await navigator.mediaDevices.getUserMedia({ video: true });
  assert.deepEqual({ ...state }, { opened: 1, live: 1, at: null });
  s.getTracks()[0].stop();
  assert.equal(state.live, 1, 'one track still runs');
  s.getTracks()[1].stop();
  s.getTracks()[1].stop(); // a second stop counts once
  assert.deepEqual({ ...state }, { opened: 1, live: 0, at: null });
  assert.equal(streams[0].tracks[1].stops, 2, 'the real stop still runs');
  vm.runInNewContext(lib.cameraTrackerSource(), { navigator: {} }); // no camera API: nothing to do
});

test('users and the Store keeper role', () => {
  assert.deepEqual(Object.keys(lib.USERS), ['admin', 'engineer', 'technician', 'storekeeper', 'requester']);
  assert.equal(lib.USERS.technician.name, 'Ahmed Hassan');
  assert.equal(lib.USERS.technician.person.code, 'T001');
  assert.equal(lib.emailFor('storekeeper', 'ar-2'), 'karim.saleh@demo-suit-4.example');
  const tech = ['dashboard.view', 'requests.create', 'workorders.view', 'workorders.create', 'workorders.execute', 'inventory.view', 'inventory.transact'];
  assert.deepEqual(lib.storeKeeperPermissions(tech), [
    'assets.view', 'dashboard.view', 'inventory.manage', 'inventory.transact', 'inventory.view', 'locations.view', 'purchasing.create', 'purchasing.receive',
    'purchasing.request', 'purchasing.view', 'reports.view', 'suppliers.manage', 'workorders.view',
  ]);
  assert.deepEqual(lib.ORGS, ['en-1', 'en-2', 'ar-1', 'ar-2']);
  assert.equal(lib.orgLang('ar-2'), 'ar');
});

test('the Store keeper role holds what the desktop store guides need, and never doing work or managing users (E13)', () => {
  // The default Technician role (TenantProvisioning.cs), and one an organization widened with editing and user management.
  const technician = ['dashboard.view', 'locations.view', 'assets.view', 'people.view', 'requests.view', 'requests.create', 'workorders.view', 'workorders.create',
    'workorders.execute', 'pm.view', 'meters.record', 'inventory.view', 'inventory.transact', 'purchasing.request', 'contracts.view', 'assets.nameplate'];
  for (const tech of [technician, [...technician, 'workorders.edit', 'users.manage']]) {
    const keeper = lib.storeKeeperPermissions(tech);
    for (const p of ['inventory.view', 'inventory.manage', 'inventory.transact', 'purchasing.view', 'purchasing.create', 'purchasing.request', 'purchasing.receive',
      'suppliers.manage', 'reports.view', 'dashboard.view', 'locations.view', 'assets.view', 'workorders.view']) assert.ok(keeper.includes(p), `holds ${p}`);
    for (const p of ['workorders.edit', 'workorders.execute', 'workorders.create', 'requests.create', 'users.manage']) assert.ok(!keeper.includes(p), `never ${p}`);
    assert.deepEqual(keeper, [...new Set(keeper)].sort(), 'sorted, once each');
  }
});

test('emailFor (carry-over 1, P21): a neutral address per organization, no worker key, unique across the four organizations', () => {
  const all = lib.ORGS.flatMap((org) => Object.keys(lib.USERS).map((user) => lib.emailFor(user, org)));
  assert.equal(all.length, 20);
  assert.equal(new Set(all).size, 20, 'unique across the organizations: the server keeps one account per address (Program.cs RequireUniqueEmail)');
  for (const address of all) {
    assert.match(address, /^[a-z]+\.[a-z]+@demo-suit-[1-4]\.example$/);
    for (const org of lib.ORGS) assert.ok(!address.includes(org), `${address} names the worker key ${org}`);
  }
  assert.deepEqual(lib.ORGS.map((org) => lib.emailFor('admin', org)), [
    'nadia.farouk@demo-suit-1.example', 'nadia.farouk@demo-suit-2.example', 'nadia.farouk@demo-suit-3.example', 'nadia.farouk@demo-suit-4.example',
  ]);
  assert.throws(() => lib.emailFor('admin', 'en-9'), { message: 'en-9 is not a capture organization.' });
});

test('domainFor (Task 17): each organization\'s mail domain, the one emailFor uses, filled into a fill as {domain}', () => {
  assert.deepEqual(lib.ORGS.map((org) => lib.domainFor(org)), ['demo-suit-1.example', 'demo-suit-2.example', 'demo-suit-3.example', 'demo-suit-4.example']);
  for (const org of lib.ORGS) assert.ok(lib.emailFor('engineer', org).endsWith(`@${lib.domainFor(org)}`), `${org}: emailFor uses domainFor`);
  assert.throws(() => lib.domainFor('en-9'), { message: 'en-9 is not a capture organization.' });
  // A fill's {domain} is the guide's own organization's (adm-users invites new.planner@{domain}, new in each of the four).
  assert.equal(lib.fillPath('new.planner@{domain}', { domain: lib.domainFor('ar-2') }), 'new.planner@demo-suit-4.example');
  const capture = source('./capture.mjs');
  assert.match(capture, /email: g\.account\.email, password: g\.account\.pw, domain: lib\.domainFor\(g\.org\) \}/);
  assert.match(capture, /const g = \{ guide, lang: setup\.lang, org: setup\.org,/);
});

test('organizationSettings (E42): the settings PUT after the sample data turns cycle counting on and keeps the rest', () => {
  const current = {
    name: 'Demo Suit',
    settings: {
      timeZone: 'UTC', defaultLanguage: 'en', aiEnabled: false, currency: 'EGP', maps: { on: false, style: 'liberty' },
      inventory: { cycleCounting: false, abcShareA: 80, dailyLines: {} },
    },
  };
  const body = lib.organizationSettings(current, 'ar');
  assert.deepEqual(body, {
    name: 'Demo Suit',
    settings: {
      timeZone: 'Africa/Cairo', defaultLanguage: 'ar', aiEnabled: true, currency: 'EGP', maps: { on: true, style: 'liberty' },
      inventory: { cycleCounting: true, abcShareA: 80, dailyLines: {} },
    },
  });
  assert.equal(current.settings.inventory.cycleCounting, false, 'the settings read are not changed in place');
  // Settings without maps or inventory yet (a new organization's defaults are filled by the server).
  assert.deepEqual(lib.organizationSettings({ name: 'Demo Suit', settings: {} }, 'en').settings,
    { timeZone: 'Africa/Cairo', defaultLanguage: 'en', aiEnabled: true, maps: { on: true }, inventory: { cycleCounting: true } });
  assert.match(source('capture.mjs'), /admin\.api\.put\('\/api\/settings', lib\.organizationSettings\(/, 'capture.mjs sends this body');
});

test('until (carry-over 7, dialogsGone): its real outcome, gone in time or still there at the end', async () => {
  const waits = [];
  const sleep = async (ms) => { waits.push(ms); };
  let looks = 0;
  assert.deepEqual(await lib.until(async () => ++looks >= 4, { tries: 20, every: 100, sleep }), { done: true, ms: 300 });
  assert.deepEqual(waits, [100, 100, 100]);
  assert.deepEqual(await lib.until(async () => true, { tries: 20, every: 100, sleep }), { done: true, ms: 0 });
  looks = 0;
  assert.deepEqual(await lib.until(async () => { looks++; return false; }, { tries: 20, every: 100, sleep }), { done: false, ms: 2000 });
  assert.equal(looks, 21, 'a last look at 2000 ms');
});

test('dialogWaitLine (carry-over 7): says whether the closing dialog went, and nothing when there was none', () => {
  assert.equal(lib.dialogWaitLine('tech-x shot a action 2', { done: true, ms: 0 }), null);
  assert.equal(lib.dialogWaitLine('tech-x shot a action 2', { done: true, ms: 300 }), 'tech-x shot a action 2: waited 300 ms for a closing dialog to go before scrolling.');
  assert.equal(lib.dialogWaitLine('tech-x shot a action 2', { done: false, ms: 2000 }), 'tech-x shot a action 2: a dialog was still open after 2000 ms; scrolling anyway.');
});

test('OPEN_DIALOGS (carry-over 7): modal dialogs and their overlays, never a popover', () => {
  // Mantine 8: a Modal's content is role="dialog" aria-modal; a Popover's dropdown (menus, date pickers, comboboxes) is role="dialog" alone.
  assert.equal(lib.MODAL_DIALOG, '[role="dialog"][aria-modal="true"]');
  const parts = lib.OPEN_DIALOGS.split(',').map((s) => s.trim());
  assert.deepEqual(parts, [lib.MODAL_DIALOG, '.mantine-Modal-overlay', '.mantine-Drawer-overlay']);
  for (const p of parts) if (p.includes('role="dialog"')) assert.ok(p.includes('[aria-modal="true"]'), `${p} would match a popover`);
});

test('untilSteady (carry-over 7, layoutStill): three equal looks 100 ms apart, or says it gave up', async () => {
  const sleep = async () => {};
  const marks = (list) => { let i = 0; return async () => list[Math.min(i++, list.length - 1)]; };
  assert.deepEqual(await lib.untilSteady(marks(['a', 'a', 'a']), { tries: 50, every: 100, sleep }), { still: true, ms: 200 });
  assert.deepEqual(await lib.untilSteady(marks(['a', 'b', 'b', 'c', 'c', 'c']), { tries: 50, every: 100, sleep }), { still: true, ms: 500 });
  let n = 0;
  assert.deepEqual(await lib.untilSteady(async () => n++, { tries: 50, every: 100, sleep }), { still: false, ms: 5000 });
});

test('stayingBars (picture fix 1, carry-over 7): fixed bars on the screen, and sticky ones stuck to their own scroll box', () => {
  const view = { top: 0, bottom: 780, width: 360 };
  const bar = (over) => ({ position: 'fixed', top: null, bottom: null, y: 0, height: 56, width: 360, box: view, onTop: true, ...over });
  // The phone: a fixed header, a bar stuck to the bottom of the screen and a tab strip stuck to its top (no scroll box: the box is the screen).
  assert.deepEqual(lib.stayingBars([bar({}), bar({ position: 'sticky', bottom: 0, y: 716, height: 64 }), bar({ position: 'sticky', top: 0, y: 0, height: 40 })], 780),
    [{ y: 0, height: 56, side: null, name: null }, { y: 716, height: 64, side: 'bottom', name: null }, { y: 0, height: 40, side: 'top', name: null }]);
  // Not bars: under a dialog's overlay, a sticky one not stuck (or with top: auto), too narrow, too tall, off the screen, no height.
  assert.deepEqual(lib.stayingBars([
    bar({ onTop: false }), bar({ position: 'sticky', top: 0, y: 300 }), bar({ position: 'sticky', y: 0 }), bar({ width: 170 }), bar({ height: 390 }),
    bar({ y: 790 }), bar({ y: -60 }), bar({ height: 0 }),
  ], 780), []);
  // The desktop: a modal 620 px wide scrolls inside its own box (y 60 to 740); its sticky header stays at the box's top edge. It is a bar,
  // though narrower than half the 1280 px screen and 60 px below the screen's top. Stuck at the box's bottom counts too.
  const modal = { top: 60, bottom: 740, width: 620 };
  assert.deepEqual(lib.stayingBars([
    bar({ position: 'sticky', top: 0, y: 60, height: 60, width: 620, box: modal }),
    bar({ position: 'sticky', bottom: 0, y: 676, height: 64, width: 620, box: modal }),
    bar({ position: 'sticky', top: 0, y: 200, height: 60, width: 620, box: modal }),
  ], 800), [{ y: 60, height: 60, side: 'top', name: null }, { y: 676, height: 64, side: 'bottom', name: null }]);
  // A fixed bar's box is the screen: a 620 px toast on a 1280 px screen is no bar.
  assert.deepEqual(lib.stayingBars([bar({ width: 620, box: { top: 0, bottom: 800, width: 1280 } })], 800), []);
});

test('stayingBars (0.44.0): a sticky header covers only what is in its own scroll box (asset-components)', () => {
  // The asset page on the desktop: the shell's fixed header (y 0 to 56), and the components table's header, sticky at the top of the
  // table's own scroll area (y 302 to 342, the area 960 px wide). The Components tab sits above the table at y 184 to 220.
  const shell = { position: 'fixed', top: 0, bottom: null, y: 0, height: 56, width: 1280, box: { top: 0, bottom: 800, width: 1280 }, onTop: true, inBox: true };
  const tableHead = (inBox) => ({ position: 'sticky', top: 0, bottom: null, y: 302, height: 40, width: 960, box: { top: 302, bottom: 422, width: 960 }, onTop: true, inBox });
  const tab = { x: 300, y: 184, width: 120, height: 36 };
  // Before: the table's header closed the band at 342, so the tab was "under a bar that stays on the screen" (no scroll can help: the
  // page is at its top and the header always sits below the tab).
  assert.equal(lib.clearOfBars(tab, lib.freeBand(lib.stayingBars([shell, tableHead(undefined)], 800), 800)), null);
  // Now: the tab is not in the table's scroll area, so only the shell's header counts and the tab shows in full.
  const forTab = lib.stayingBars([shell, tableHead(false)], 800);
  assert.deepEqual(forTab, [{ y: 0, height: 56, side: null, name: null }]);
  assert.deepEqual(lib.clearOfBars(tab, lib.freeBand(forTab, 800)), tab);
  // A row inside the table still meets its header: a row scrolled half under it is cut to the part below it.
  const row = { x: 300, y: 322, width: 960, height: 40 };
  assert.deepEqual(lib.clearOfBars(row, lib.freeBand(lib.stayingBars([shell, tableHead(true)], 800), 800)), { ...row, y: 342, height: 20 });
  // A fixed bar has no scroll box of its own: inBox does not apply to it.
  assert.deepEqual(lib.stayingBars([{ ...shell, inBox: false }], 800), [{ y: 0, height: 56, side: null, name: null }]);
});

test('stayingBars and freeBand (0.44.0 fix 1): a sticky bar closes the band from the edge it is stuck to (asset-labels, wo-find)', () => {
  // The assets list with a row ticked: the bulk bar pushes the table down, so its sticky header (stuck to the top of the table's own
  // scroll area, y 460 to 500) has its middle in the screen's lower half. The first row's tick box is just below it.
  const screen = { top: 0, bottom: 800, width: 1280 };
  const shell = { position: 'fixed', top: 0, bottom: null, y: 0, height: 56, width: 1280, box: screen, onTop: true, inBox: true, name: 'header.mantine-AppShell-header' };
  const head = { position: 'sticky', top: 0, bottom: null, y: 460, height: 40, width: 960, box: { top: 460, bottom: 900, width: 960 }, onTop: true, inBox: true, name: 'thead.mantine-datatable-header' };
  const tick = { x: 300, y: 512, width: 20, height: 20 };
  const bars = lib.stayingBars([shell, head], 800);
  assert.deepEqual(bars, [{ y: 0, height: 56, side: null, name: 'header.mantine-AppShell-header' }, { y: 460, height: 40, side: 'top', name: 'thead.mantine-datatable-header' }]);
  // Before: by its middle the header was a bottom bar, so the band ended at 460 and the tick box was "under a bar that stays on the screen".
  const byMiddle = bars.map(({ side, ...b }) => b);
  assert.equal(lib.clearOfBars(tick, lib.freeBand(byMiddle, 800)), null);
  // Now: it is stuck to the top of its box, so it closes the band from the top and the tick box below it shows in full.
  assert.deepEqual(lib.freeBand(bars, 800), { top: 500, bottom: 800 });
  assert.deepEqual(lib.clearOfBars(tick, lib.freeBand(bars, 800)), tick);
  // A sticky bar stuck to the bottom of a box in the screen's upper half closes the band from the bottom; a fixed one goes by its middle.
  const foot = { position: 'sticky', top: null, bottom: 0, y: 260, height: 40, width: 600, box: { top: 60, bottom: 300, width: 600 }, onTop: true, inBox: true };
  assert.deepEqual(lib.freeBand(lib.stayingBars([foot], 800), 800), { top: 0, bottom: 260 });
  assert.deepEqual(lib.freeBand(lib.stayingBars([{ ...shell, y: 744 }], 800), 800), { top: 0, bottom: 744 });
});

test('notClearMessage (0.44.0 fix 1): the start it always had, then the bar by name, or that the anchor is off the screen', () => {
  const start = 'plan-board step 3: anchor plan.board.first-person is under a bar that stays on the screen; scroll to it first.';
  const bars = [{ y: 0, height: 56, side: null, name: 'header.mantine-AppShell-header' }, { y: 716, height: 64, side: null, name: 'div.tech-bar' }];
  const say = (rect, vh = 780, b = bars) => lib.notClearMessage('plan-board step 3', 'plan.board.first-person', { x: 0, width: 100, ...rect }, b, vh);
  assert.equal(say({ y: 730, height: 30 }), `${start} It is at y 730 to 760, under div.tech-bar (y 716 to 780); the free band is y 56 to 716.`);
  assert.equal(say({ y: 10, height: 30.4 }), `${start} It is at y 10 to 40, under header.mantine-AppShell-header (y 0 to 56); the free band is y 56 to 716.`);
  assert.equal(say({ y: 912, height: 30 }, 800), `${start} No bar covers it: it is below the screen (y 912 to 942; the screen ends at 800).`);
  assert.equal(say({ y: -80, height: 30 }, 800), `${start} No bar covers it: it is above the screen (y -80 to -50).`);
  // A bar with no name, and a sticky one by the edge it is stuck to.
  assert.equal(say({ y: 470, height: 20 }, 800, [{ y: 460, height: 40, side: 'top', name: null }]),
    `${start} It is at y 470 to 490, under a bar (y 460 to 500); the free band is y 500 to 800.`);
  for (const rect of [{ y: 730, height: 30 }, { y: 912, height: 30 }]) assert.ok(say(rect).startsWith(start));
});

test('tabChoice and noTabMessage (0.44.0 fix 1): one tab, else one segmented choice, else look again; then say what was there', () => {
  assert.equal(lib.tabChoice(1, 0), 'tab');
  assert.equal(lib.tabChoice(1, 1), 'tab');
  assert.equal(lib.tabChoice(0, 1), 'segment');
  assert.equal(lib.tabChoice(2, 1), 'segment');
  assert.equal(lib.tabChoice(0, 0), null, 'not drawn yet: look again');
  assert.equal(lib.tabChoice(2, 0), null);
  assert.equal(lib.tabChoice(0, 2), null);
  assert.equal(lib.noTabMessage('health', 0, 0, 15_000), 'there is no tab health after 15 s');
  assert.equal(lib.noTabMessage('health', 2, 0, 15_000), 'there are 2 tabs health on the screen after 15 s; there should be one');
  assert.equal(lib.noTabMessage('Interval', 0, 2, 15_000), 'there are 2 segmented choices Interval after 15 s; there should be one');
});

test('pointerTarget (Task 17 fix round 1): a select is clicked on itself unless its own field box takes the point', () => {
  // A tiny DOM: nodes with parents; contains and closest walk up; elementFromPoint answers what the test puts at the anchor's centre.
  const node = (cls, parent = null) => ({
    cls, parent,
    contains(other) { for (let n = other; n; n = n.parent) if (n === this) return true; return false; },
    closest(sel) { const c = sel.slice(1); for (let n = this; n; n = n.parent) if (n.cls === c) return n; return null; },
  });
  const page = (hit) => {
    const field = node('mantine-Input-input');
    const input = node('mantine-MultiSelect-inputField', node('pills', field));
    const at = [];
    input.ownerDocument = { elementFromPoint: (x, y) => { at.push([x, y]); return hit({ field, input }); } };
    input.getBoundingClientRect = () => ({ left: 100, top: 40, width: 60, height: 20 });
    return { input, at };
  };
  // A searchable select or a plain Select: the input (or its own child) is on top, so the click stays as it was.
  let p = page(({ input }) => input);
  assert.equal(lib.pointerTarget(p.input), 'self');
  assert.deepEqual(p.at, [[130, 50]]);
  p = page(({ input }) => node('icon', input));
  assert.equal(lib.pointerTarget(p.input), 'self');
  // A MultiSelect that is not searchable (Settings › Users › Roles): its readonly input lets the field box, or a part of it, take the point.
  assert.equal(lib.pointerTarget(page(({ field }) => field).input), 'field');
  assert.equal(lib.pointerTarget(page(({ field }) => node('pill', field)).input), 'field');
  // Something else on top (a dialog still closing) is not the field: the old click, with Playwright's wait, handles it.
  assert.equal(lib.pointerTarget(page(() => node('mantine-Modal-overlay')).input), 'other');
  // Off the screen: nothing at the point; the action scrolls it in and asks again.
  assert.equal(lib.pointerTarget(page(() => null).input), 'off');
  // An anchor that is itself the field box never counts as covered by itself.
  const box = node('mantine-Input-input');
  box.ownerDocument = { elementFromPoint: () => node('mantine-Modal-overlay') };
  box.getBoundingClientRect = () => ({ left: 0, top: 0, width: 10, height: 10 });
  assert.equal(lib.pointerTarget(box), 'other');
  // The select action uses it, and clicks the same point with the mouse only when the field takes it.
  const capture = source('./capture.mjs');
  assert.match(capture, /let lands = await loc\.evaluate\(lib\.pointerTarget\);/);
  assert.match(capture, /if \(lands === 'field'\) \{\n\s+const box = await loc\.boundingBox\(\);\n\s+await g\.page\.mouse\.click\(box\.x \+ box\.width \/ 2, box\.y \+ box\.height \/ 2\);\n\s+\} else await loc\.click\(\);/);
});

test('the camera tracker keeps its count over a full page load in the tab, and cameraRead (0.44.0 fix 1, tech-scan)', async () => {
  const storage = () => ({ m: new Map(), getItem(k) { return this.m.has(k) ? this.m.get(k) : null; }, setItem(k, v) { this.m.set(k, String(v)); } });
  const camera = () => ({ mediaDevices: { async getUserMedia() { const t = { stop() {} }; return { getTracks: () => [t] }; } } });
  const tab = storage();
  // The scan page opens the camera.
  const scanPage = { navigator: camera(), sessionStorage: tab, location: { href: 'http://localhost:8080/tech/scan' } };
  vm.runInNewContext(lib.cameraTrackerSource(), scanPage);
  const before = vm.runInNewContext('__cmxCamera', scanPage);
  await scanPage.navigator.mediaDevices.getUserMedia({ video: true });
  assert.deepEqual({ ...before }, { opened: 1, live: 1, at: 'http://localhost:8080/tech/scan' });
  assert.deepEqual(JSON.parse(tab.getItem(lib.CAMERA_KEY)), { opened: 1, at: 'http://localhost:8080/tech/scan' });
  assert.equal(lib.cameraRead(before, 'http://localhost:8080/tech/scan'), false, 'running: not read yet');
  assert.equal(lib.cameraRead(before, 'http://localhost:8080/tech/place/asset/x'), true, 'the page went on (its camera stops as it goes)');
  // The code sends the phone to the full app: a new document in the same tab keeps the count, and its camera runs no more.
  const fullApp = { navigator: camera(), sessionStorage: tab, location: { href: 'http://localhost:8080/assets/x' } };
  vm.runInNewContext(lib.cameraTrackerSource(), fullApp);
  const after = vm.runInNewContext('__cmxCamera', fullApp);
  assert.deepEqual({ ...after }, { opened: 1, live: 0, at: 'http://localhost:8080/tech/scan' });
  assert.equal(lib.cameraRead(after, 'http://localhost:8080/assets/x'), true);
  // No camera yet, or no tracker: not read. A storage that fails leaves the count in the page only.
  assert.equal(lib.cameraRead({ opened: 0, live: 0, at: null }, 'http://localhost:8080/tech/scan'), false);
  assert.equal(lib.cameraRead(undefined, 'http://localhost:8080/tech/scan'), false);
  const broken = { navigator: camera(), sessionStorage: { getItem() { throw new Error('denied'); }, setItem() { throw new Error('denied'); } }, location: { href: 'h' } };
  vm.runInNewContext(lib.cameraTrackerSource(), broken);
  await broken.navigator.mediaDevices.getUserMedia({ video: true });
  assert.deepEqual({ ...vm.runInNewContext('__cmxCamera', broken) }, { opened: 1, live: 1, at: 'h' });
});

test('scanLanding and scanTimeoutMessage (0.44.0 fix 1, tech-scan): where the phone went, and what a timeout saw', () => {
  assert.equal(lib.scanLanding('/tech/place/asset/0b6c'), null);
  assert.equal(lib.scanLanding('/tech'), null);
  assert.equal(lib.scanLanding('/assets/0b6c'),
    "the phone read the code but opened the full app at /assets/0b6c, not its own page: the record was not in the phone's copy (its places) when the code was read");
  assert.notEqual(lib.scanLanding('/technical'), null);
  assert.equal(lib.scanTimeoutMessage(30_000, { path: '/tech/scan', camera: { opened: 1, live: 1 }, alert: null }),
    'the page did not read the code in 30 s (the camera opened 1 time(s), 1 still running; at /tech/scan)');
  assert.equal(lib.scanTimeoutMessage(30_000, { path: '/tech/scan', camera: { opened: 0, live: 0 }, alert: 'Camera problem (NotAllowedError)' }),
    'the page did not read the code in 30 s (the camera opened 0 time(s), 0 still running; at /tech/scan; the page says "Camera problem (NotAllowedError)")');
  assert.equal(lib.scanTimeoutMessage(30_000, { path: '?', camera: null, alert: null }), 'the page did not read the code in 30 s (no camera tracker on the page; at ?)');
});

test('keepGoingLine and keepGoingReport (0.44.0): one line per failure as it happens, then every failure grouped by organization', () => {
  const step1 = 'asset-components step 1: anchor asset.tab.components is under a bar that stays on the screen; scroll to it first.';
  assert.equal(lib.keepGoingLine('en-1', 'asset-components', step1), `en-1: asset-components failed; going on. ${step1}`);
  // A failure that is not a RunError is its stack: only its first line is said at once.
  const stack = 'TimeoutError: page.waitForFunction: Timeout 30000ms exceeded.\n    at scan (/opt/capture/src/capture.mjs:712:16)';
  assert.equal(lib.keepGoingLine('ar-2', 'tech-scan', stack), 'ar-2: tech-scan failed; going on. TimeoutError: page.waitForFunction: Timeout 30000ms exceeded.');
  const report = lib.keepGoingReport([
    { org: 'en-1', guide: 'asset-components', message: step1 },
    { org: 'en-1', guide: 'pm-add', message: 'pm-add shot form, action 2 (click pm.save): anchor pm.save is not on the screen.' },
    { org: 'ar-2', guide: 'tech-scan', message: stack },
  ]);
  assert.equal(report, [
    '3 guide(s) failed in this keep-going run:',
    '',
    'en-1 (2):',
    '  asset-components:',
    `    ${step1}`,
    '  pm-add:',
    '    pm-add shot form, action 2 (click pm.save): anchor pm.save is not on the screen.',
    '',
    'ar-2 (1):',
    '  tech-scan:',
    '    TimeoutError: page.waitForFunction: Timeout 30000ms exceeded.',
    '        at scan (/opt/capture/src/capture.mjs:712:16)',
  ].join('\n'));
  // The runner: unset, a guide's error ends the run as before; set, it is noted and the loop goes on. Whatever ends the run (the count of
  // failed guides, a setup error, an unhandled rejection) goes through fail(), which lists the failures first; plan and write never run.
  const cap = source('./capture.mjs');
  assert.match(cap, /^const KEEP_GOING = process\.env\.HELP_SHOTS_KEEP_GOING === '1';$/m);
  assert.match(cap, /if \(!KEEP_GOING\) throw e;/);
  assert.match(cap, /^function fail\(text, code\) \{\n {2}if \(FAILURES\.length > 0\) say\(lib\.keepGoingReport\(FAILURES\)\);$/m);
  assert.match(cap, /if \(FAILURES\.length > 0\) throw new RunError\(`\$\{FAILURES\.length\} guide\(s\) failed \(listed above\); nothing was written\.`\);\n\n {4}const p = plan\(/);
  assert.match(source('../help-shots.sh'), /^export HELP_SHOTS_KEEP_GOING="\$\{HELP_SHOTS_KEEP_GOING:-\}"$/m);
});

test('signaturePath: a fixed stroke inside the pad', () => {
  const pts = lib.signaturePath({ x: 10, y: 20, width: 200, height: 100 });
  assert.ok(pts.length >= 8);
  for (const p of pts) assert.ok(p.x > 10 && p.x < 210 && p.y > 20 && p.y < 120);
  assert.deepEqual(lib.signaturePath({ x: 10, y: 20, width: 200, height: 100 }), pts);
});

test('source check: help-shots.sh never shows SA_PASSWORD, capture.mjs prints only through redact', () => {
  const sh = source('../help-shots.sh');
  assert.doesNotMatch(sh, /^\s*set\s+-[a-wyz]*x/m, 'no set -x');
  assert.doesNotMatch(sh, /^\s*set\s+-o\s+xtrace/m, 'no set -o xtrace');
  for (const line of sh.split('\n').filter((l) => l.includes('SA_PASSWORD'))) {
    assert.doesNotMatch(line, /\becho\b|\bprintf\b|>|\btee\b|\bcat\b/, `SA_PASSWORD line: ${line}`);
  }
  assert.match(sh, /openssl rand -hex 16/);
  assert.match(sh, /^export COMPOSE_PROJECT_NAME=cmx-help SQL_PORT=14339 APP_PORT=18089 MAIL_UI_PORT=18029$/m);
  // capture.mjs prints in exactly one way: console.log or console.error of lib.redact(text, SECRETS), inside its say() and fail() helpers;
  // no call of those helpers names a password.
  const cap = source('./capture.mjs');
  const calls = cap.match(/console\.\w+\([^\n]*/g) ?? [];
  assert.ok(calls.length > 0);
  for (const c of calls) assert.match(c, /^console\.(log|error)\(lib\.redact\(text, SECRETS\)\)/, c);
  assert.doesNotMatch(cap, /\b(say|fail)\([^;\n]*\b(passwords?|SA_PASSWORD)\b/);
  assert.doesNotMatch(cap, /process\.(stdout|stderr)\.write/);
  // M2: Node's own report of an unhandled failure would print an unredacted stack; both go through fail().
  assert.match(cap, /^process\.on\('unhandledRejection', \(e\) => fail\(\.\.\.failure\(e\)\)\);$/m);
  assert.match(cap, /^process\.on\('uncaughtException', \(e\) => fail\(\.\.\.failure\(e\)\)\);$/m);
  for (const file of ['./record-tiles.mjs']) assert.doesNotMatch(source(file), /password|SA_PASSWORD/i);
});

test('passwordFillProblem (M4): {password} goes only into a password field', () => {
  assert.equal(lib.passwordFillProblem('{password}', 'password'), null);
  assert.equal(lib.passwordFillProblem('{password}', 'text'), '{password} goes only into a password field; this field is text.');
  assert.equal(lib.passwordFillProblem({ en: 'x', ar: '{password}' }, 'textarea'), '{password} goes only into a password field; this field is textarea.');
  assert.equal(lib.passwordFillProblem('{email}', 'email'), null);
  assert.equal(lib.passwordFillProblem('Pump {passwordless}', 'text'), null);
  assert.equal(lib.passwordFillProblem('', 'text'), null);
});

test('pageErrorMessage (M3): the label and the first error, with a count of the rest', () => {
  assert.equal(lib.pageErrorMessage('tech-x shot list, action 2 (click a)', []), null);
  assert.equal(lib.pageErrorMessage('tech-x shot list', ['Failed to fetch dynamically imported module']), 'tech-x shot list: the page failed: Failed to fetch dynamically imported module');
  assert.equal(lib.pageErrorMessage('tech-x shot list', ['a', 'b', 'c']), 'tech-x shot list: the page failed: a (and 2 more)');
});

test('addressedTo (0.43.0): only a message to the exact address, case aside; a looser search match is never taken', () => {
  const to = (...addresses) => ({ ID: 'm1', To: addresses.map((Address) => ({ Name: '', Address })) });
  const email = lib.emailFor('admin', 'en-1');
  assert.equal(lib.addressedTo(to(email), email), true);
  assert.equal(lib.addressedTo(to(email.toUpperCase()), email), true);
  assert.equal(lib.addressedTo(to('someone@other.test', email), email), true);
  // What Mailpit's `to:` search also finds: an address that contains this one, or one this one contains.
  assert.equal(lib.addressedTo(to(`x.${email}`), email), false);
  assert.equal(lib.addressedTo(to(`${email}.other`), email), false);
  assert.equal(lib.addressedTo(to(email.slice(1)), email), false);
  assert.equal(lib.addressedTo({ ID: 'm1', Cc: [{ Name: '', Address: email }], To: [] }, email), false);
  assert.equal(lib.addressedTo({ ID: 'm1', To: null }, email), false);
  assert.equal(lib.addressedTo({ ID: 'm1' }, email), false);
  assert.equal(lib.addressedTo(to(''), ''), false);
  // The runner reads only such messages for the sign-up link.
  assert.match(source('./capture.mjs'), /\.filter\(\(s\) => lib\.addressedTo\(s, email\)\)/);
});

test('map files (T3): one recorded style path, the same in the library, help-shots.sh, compose.yml and capture.mjs', () => {
  assert.equal(lib.mapStyleFile(), 'tiles.openfreemap.org/styles/liberty.body');
  assert.equal(lib.MAP_FILES_MISSING, 'Map files are missing: run scripts/help-shots/record-tiles.mjs first (see its header).');
  const sh = source('../help-shots.sh');
  assert.ok(sh.includes(`"$ROOT/scripts/help-shots/tiles/${lib.mapStyleFile()}"`), 'help-shots.sh checks the recorded style');
  assert.ok(sh.includes(`echo "${lib.MAP_FILES_MISSING}" >&2`), 'help-shots.sh gives the message');
  assert.ok(sh.indexOf(lib.mapStyleFile()) < sh.indexOf('docker build'), 'the check comes before anything is built');
  assert.match(source('./compose.yml'), new RegExp(`^\\s+Maps__StyleUrl: ${lib.MAP_STYLE_URL}$`, 'm'));
  assert.match(source('./capture.mjs'), /existsSync\(join\(SRC, 'tiles', lib\.mapStyleFile\(\)\)\)\) throw new RunError\(lib\.MAP_FILES_MISSING\)/);
  assert.match(source('./record-tiles.mjs'), /const STYLE_URL = lib\.MAP_STYLE_URL;/);
  // T1: the recorded files stay out of git, the folder's .gitkeep stays in; T2: the app image's context leaves the capture out.
  const gitignore = source('../../.gitignore');
  assert.match(gitignore, /^scripts\/help-shots\/tiles\/\*$/m);
  assert.match(gitignore, /^!scripts\/help-shots\/tiles\/\.gitkeep$/m);
  assert.match(source('../../.dockerignore'), /^scripts\/help-shots$/m);
});

test('the capture image and container (M5, M6): only the package files in the build context, and every variable read is set', () => {
  const ignore = source('./.dockerignore').split('\n').filter((l) => l && !l.startsWith('#'));
  assert.deepEqual(ignore, ['*', '!package*.json']);
  const copies = [...source('./Dockerfile').matchAll(/^COPY\s+(.+)\s+\S+$/gm)].flatMap((m) => m[1].split(/\s+/));
  assert.deepEqual(copies, ['package.json', 'package-lock.json']);
  // The capture service's environment and what capture.mjs reads from process.env are the same set.
  const compose = source('./compose.yml');
  const env = compose.slice(compose.lastIndexOf('\n  capture:')).split(/\n    environment:\n/)[1];
  const set = [...env.matchAll(/^ {6}([A-Z_]+):/gm)].map((m) => m[1]).sort();
  const read = [...new Set([...source('./capture.mjs').matchAll(/process\.env\.([A-Z_]+)/g)].map((m) => m[1]))].sort();
  assert.deepEqual(set, read);
});

test('capture fix 3: no waitForFunction or evaluate in capture.mjs takes a string, which the page evaluates and its CSP refuses', () => {
  const cap = source('./capture.mjs');
  const strings = [...cap.matchAll(/\.(waitForFunction|evaluate|evaluateHandle)\(\s*(`|'|")/g)].map((m) => `${m[1]}(${m[2]}`);
  assert.deepEqual(strings, [], 'pass a function; Playwright sends a string for eval inside the page, and the app has no unsafe-eval');
  assert.match(cap, /waitForFunction\(readCamera,/, 'the scan wait passes the function built from lib.cameraRead');
});
