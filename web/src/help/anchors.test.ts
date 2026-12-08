import { describe, expect, it } from 'vitest';
import { anchorsIn, nonLiteralAnchors, sourceFiles, type SourceFile } from './anchors';

const files = (text: string, path = 'src/x.tsx'): SourceFile[] => [{ path, text }];
const found = (text: string) => [...anchorsIn(files(text)).keys()];

/** Every anchor of the technician screens (0.43.0, Task 6, with the pre-flight corrections): each is in the source exactly once. */
const TECH_ANCHORS = [
  // Login and the two-step page
  'auth.login.email', 'auth.login.password', 'auth.login.submit', 'account.two-step.start',
  // Phone shell
  'tech.shell.status', 'tech.shell.strip', 'tech.shell.full-app', 'tech.shell.sync', 'tech.shell.help', 'tech.shell.night', 'tech.shell.sign-out',
  'tech.nav.jobs', 'tech.nav.scan', 'tech.nav.sync',
  // Sync page
  'tech.sync.fingerprint', 'tech.sync.two-step', 'tech.sync.help', 'tech.sync.whats-new', 'tech.sync.help-pictures', 'tech.sync.refresh', 'tech.sync.language', 'tech.sync.queue',
  // My jobs
  'tech.jobs.search', 'tech.jobs.day', 'tech.jobs.stock', 'tech.jobs.qualifications', 'tech.jobs.tools', 'tech.jobs.list', 'tech.jobs.map', 'tech.jobs.nearest', 'tech.jobs.first', 'tech.jobs.new', 'tech.jobs.groups',
  'tech.jobs.map-hint', 'tech.map.drawn',
  // The job
  'tech.job.status', 'tech.job.notes', 'tech.job.docs', 'tech.job.start', 'tech.job.finish', 'tech.job.hold', 'tech.job.complete', 'tech.job.checklist',
  'tech.job.photos', 'tech.job.camera', 'tech.job.pick-photo', 'tech.job.comment', 'tech.job.hours', 'tech.job.downtime', 'tech.job.actions', 'tech.job.cancel',
  'tech.job.add-steps', 'tech.job.parts', 'tech.job.tools', 'tech.job.log-hours', 'tech.job.gone',
  // The job's dialogs
  'tech.checklist.first-ok', 'tech.checklist.reading', 'tech.checklist.range', 'tech.checklist.photo', 'tech.safety.steps', 'tech.safety.first-ok',
  'tech.hold.reason', 'tech.hold.save', 'tech.comment.text', 'tech.comment.send', 'tech.hours.hours', 'tech.hours.crew', 'tech.hours.save',
  'tech.downtime.stop', 'tech.downtime.back', 'tech.downtime.when', 'tech.downtime.save',
  'tech.complete.ai', 'tech.complete.ai-ticks', 'tech.complete.work-done', 'tech.complete.cause', 'tech.complete.code', 'tech.complete.dictate',
  'tech.complete.my-signature', 'tech.complete.their-signature', 'tech.complete.signer', 'tech.complete.send',
  'tech.cancel.reason', 'tech.cancel.save', 'tech.add-steps.task', 'tech.add-steps.save',
  // Safety
  'tech.safety.section', 'tech.safety.permit', 'tech.safety.apply', 'tech.safety.lock-number', 'tech.safety.apply-save', 'tech.safety.verify', 'tech.safety.remove',
  'tech.safety.remove-save', 'tech.safety.sign-off', 'tech.safety.signature', 'tech.safety.checked-at',
  'tech.safety.permit-status', 'tech.safety.permit-until', 'tech.safety.lock-state',
  // Parts, units, part search
  'tech.parts.request', 'tech.parts.qty', 'tech.parts.request-send', 'tech.parts.ready', 'tech.parts.use', 'tech.part-search.input', 'tech.part-search.first',
  'tech.job.request-parts', 'tech.parts.use-save', 'tech.parts.needed-by',
  'tech.units.scan', 'tech.units.fit', 'tech.units.pick', 'tech.units.fit-save', 'tech.units.remove', 'tech.units.fitted',
  // Tools and qualifications
  'tech.tools.checkout', 'tech.tools.crib-first', 'tech.tools.checkout-save', 'tech.tools.return', 'tech.tools.return-job', 'tech.tools.return-save', 'tech.tools.mine', 'tech.tools.list', 'tech.qualifications.list', 'tech.qualifications.cards',
  // Stock
  'tech.part.stock', 'tech.part.issue', 'tech.count.qty', 'tech.count.save', 'tech.receive.order', 'tech.receive.line', 'tech.receive.qty', 'tech.receive.save',
  'tech.stock.receive', 'tech.stock.count',
  // Scan and places
  'tech.scan.camera', 'tech.scan.code', 'tech.scan.open',
  'tech.place.report', 'tech.place.report-text', 'tech.place.report-send', 'tech.place.meter', 'tech.place.meter-value', 'tech.place.meter-save', 'tech.place.gps', 'tech.place.position',
  'tech.place.nameplate', 'tech.place.report-description', 'tech.place.report-priority', 'tech.place.report-down',
  // Nameplate, day, new work order
  'tech.nameplate.photo', 'tech.nameplate.send', 'tech.nameplate.review', 'tech.day.prev', 'tech.day.next', 'tech.day.hours', 'tech.day.job',
  'tech.new-wo.what', 'tech.new-wo.asset', 'tech.new-wo.create',
];

describe('the anchor scanner', () => {
  it('finds each literal form of D3', () => {
    expect(found('<Button data-help="a.b">x</Button>')).toEqual(['a.b']);
    expect(found(`<Button data-help={'a.c'}>x</Button>`)).toEqual(['a.c']);
    expect(found('<Button data-help={"a.d"}>x</Button>')).toEqual(['a.d']);
    expect(found(`<Button {...(p ? { 'data-help': 'a.e' } : { "data-help": "a.f" })} />`)).toEqual(['a.e', 'a.f']);
    expect(found(`<Card {...helpFirst(i, 'tech.jobs.first')} />`)).toEqual(['tech.jobs.first']);
  });

  it('finds the helpFirst anchors, whatever the first argument looks like', () => {
    const calls: [string, string][] = [
      ['i', 'tech.jobs.first'], ['groups.slice(0, gi).reduce((n, x) => n + x.items.length, 0) + ji', 'tech.jobs.first2'],
      ['n', 'tech.safety.permit'], ['n', 'tech.safety.apply'], ['n', 'tech.safety.verify'], ['n', 'tech.safety.remove'], ['n', 'tech.units.remove'],
      ['n', 'tech.parts.use'], ['n', 'tech.place.meter'], ['n', 'tech.day.hours'], ['n', 'tech.tools.return'], ['n', 'tech.tools.return-job'],
      ['n', 'tech.tools.crib-first'], ['n', 'tech.part-search.first'], ['marks.ok', 'tech.checklist.first-ok'],
      ['n', 'tech.safety.permit-status'], ['n', 'tech.safety.permit-until'], ['n', 'tech.safety.lock-state'], ['n', 'tech.units.fitted'], ['marks.reading', 'tech.checklist.range'],
    ];
    for (const [expr, anchor] of calls) expect(found(`<X {...helpFirst(${expr}, '${anchor}')} />`)).toEqual([anchor]);
  });

  it('counts one entry per appearance, with the path', () => {
    const all = anchorsIn([
      { path: 'src/a.tsx', text: '<A data-help="x.y" />\n<B data-help="x.y" />' },
      { path: 'src/b.tsx', text: '<A data-help="x.y" /><C data-help="z" />' },
    ]);
    expect(all.get('x.y')).toEqual(['src/a.tsx', 'src/a.tsx', 'src/b.tsx']);
    expect(all.get('z')).toEqual(['src/b.tsx']);
  });

  it('does not take a selector, a crop marker or a mask as an anchor', () => {
    expect(found(`const SEARCH = 'input[data-help="help.search"]'; <A data-help-crop="main" data-help-mask data-help-drawer />`)).toEqual([]);
  });

  it('lists a non-literal anchor with its path and line, and does not count it', () => {
    const text = ['<A data-help="ok.one" />', '<B data-help={name} />', '<C data-help={`tech.${x}`} />', "<D {...{ 'data-help': key }} />", "<E data-help={'ok.two'} />"].join('\n');
    expect(nonLiteralAnchors(files(text, 'src/p.tsx'))).toEqual(['src/p.tsx:2', 'src/p.tsx:3', 'src/p.tsx:4']);
    expect(found(text)).toEqual(['ok.one', 'ok.two']);
    expect(nonLiteralAnchors(files("<A data-help={p ? 'a' : 'b'} />"))).toEqual(['src/x.tsx:1']);
  });

  it('skips tests, src/test, the guides and the scanner\'s own files', () => {
    const kept = sourceFiles([
      { path: '/src/tech/JobPage.tsx', text: 'a' },
      { path: '/src/tech/JobPage.test.tsx', text: 'b' },
      { path: '/src/help/anchors.test.ts', text: 'c' },
      { path: '/src/test/render.tsx', text: 'd' },
      { path: '/src/help/guides/en/job.ts', text: 'e' },
      { path: '/src/help/guides/x.tsx', text: 'f' },
      { path: '/src/help/anchors.ts', text: 'g' },
      { path: '/src/help/shell/anchor.ts', text: 'g2' },
      { path: '/src/help/shell/HelpButton.tsx', text: 'g3' },
      { path: '/src/styles.css', text: 'h' },
    ]);
    expect(kept.map((f) => f.path)).toEqual(['src/tech/JobPage.tsx', 'src/help/shell/HelpButton.tsx']);
  });

  // Task 10 (Task 6 review minors): the four holes of the literal rule, each planted.
  it('flags a helpFirst whose anchor is not one literal, and does not count it (fix 1)', () => {
    const text = ['<A {...helpFirst(i, name)} />', '<B {...helpFirst(i, `tech.${x}`)} />', "<C {...helpFirst(i, p ? 'a.b' : 'a.c')} />", "<D {...helpFirst(i, 'ok.one')} />"].join('\n');
    expect(nonLiteralAnchors(files(text, 'src/p.tsx'))).toEqual(['src/p.tsx:1', 'src/p.tsx:2', 'src/p.tsx:3']);
    expect(found(text)).toEqual(['ok.one']);
  });

  it('takes a literal only when it is the whole value, so \'a\' + b is flagged and not counted (fix 2)', () => {
    const text = ["<A {...{ 'data-help': 'tech.a' + b }} />", "<B {...helpFirst(i, 'tech.b' + c)} />", "<C data-help={'tech.c' + d} />", "<D {...{ 'data-help': 'ok.two' }} />"].join('\n');
    expect(nonLiteralAnchors(files(text, 'src/p.tsx'))).toEqual(['src/p.tsx:1', 'src/p.tsx:2', 'src/p.tsx:3']);
    expect(found(text)).toEqual(['ok.two']);
    expect(found(`f({ 'data-help': 'ok.three' }); g({ "data-help": "ok.four", x: 1 })`)).toEqual(['ok.three', 'ok.four']);
  });

  it('counts a JSX attribute in single quotes as an anchor (fix 3)', () => {
    expect(found("<Button data-help='tech.single'>x</Button>")).toEqual(['tech.single']);
    expect(nonLiteralAnchors(files("<Button data-help='tech.single'>x</Button>"))).toEqual([]);
    expect(nonLiteralAnchors(files('<Button data-help=x>y</Button>\n<C data-help="" />'))).toEqual(['src/x.tsx:1', 'src/x.tsx:2']);
  });

  it('ends a helpFirst call at its own ), so a later call\'s literal is no anchor (fix 4)', () => {
    const text = ["const a = helpFirst(i); f(n, 'tech.not-an-anchor');", "<B {...helpFirst(rows.slice(0, k).length, 'ok.five')} />"].join('\n');
    expect(found(text)).toEqual(['ok.five']);
    expect(nonLiteralAnchors(files(text, 'src/p.tsx'))).toEqual(['src/p.tsx:1']);
    expect(nonLiteralAnchors(files("<A {...helpFirst(i, 'never.closed'} />"))).toEqual(['src/x.tsx:1']);
  });
});

describe('the real source', () => {
  const sources = Object.entries(import.meta.glob(['/src/**/*.ts', '/src/**/*.tsx'], { query: '?raw', import: 'default', eager: true }) as Record<string, string>)
    .map(([path, text]) => ({ path, text }));
  const real = sourceFiles(sources);
  const all = anchorsIn(real);

  it('reads the sources, not nothing', () => {
    expect(real.length).toBeGreaterThan(100);
    expect(real.some((f) => f.path.endsWith('.test.tsx') || f.path.startsWith('src/help/guides/'))).toBe(false);
  });

  it('has every technician anchor exactly once', () => {
    const wrong = TECH_ANCHORS.filter((a) => (all.get(a) ?? []).length !== 1).map((a) => `${a} x${(all.get(a) ?? []).length}`);
    expect(wrong).toEqual([]);
    expect(new Set(TECH_ANCHORS).size).toBe(TECH_ANCHORS.length);
  });

  it('keeps none of the names Task 6 dropped, in the list or in the source', () => {
    const dropped = ['tech.shell.menu', 'tech.menu.qualifications', 'tech.menu.tools', 'tech.jobs.view', 'tech.safety.steps-done', 'tech.parts.part', 'tech.stock.search', 'tech.stock.first', 'tech.place.gps-save'];
    expect(dropped.filter((a) => TECH_ANCHORS.includes(a) || all.has(a))).toEqual([]);
  });

  // "No anchor twice" and "every anchor one literal" over the real source are the guard's (help.test.ts, checkAnchors), with its messages.
});
