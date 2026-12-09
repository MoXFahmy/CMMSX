import { describe, expect, it } from 'vitest';
import schema from './guide.schema.json';
import {
  ACTIONS, ANCHOR_RE, GUIDE_ID_RE, GUIDE_REQUIRED, LIMITS, MUTATING, SHOT_ID_RE,
  validateAllowlist, validateGuide, validateManifest, validateModules, validatePaths, validateWhatsNew,
} from './format';

const PATH = 'web/src/help/guides/tech/tech-start-job.json';

/** The spec's example guide (§1), with the real label keys. */
const example = () => ({
  schema: 1,
  id: 'tech-start-job',
  kind: 'task',
  device: 'phone',
  module: 'work-orders',
  roles: ['technician'],
  since: '0.43.0',
  routes: ['/tech/jobs/:id'],
  permissions: ['workorders.execute'],
  offline: true,
  doItNow: '/tech',
  title: { en: 'Start a job', ar: 'ابدأ العمل على أمر' },
  summary: {
    en: 'Tell CMX you are working on the job, so the time is counted.',
    ar: 'أخبر CMX أنك بدأت العمل حتى يُحسب الوقت.',
  },
  keywords: { en: ['begin', 'start work', 'wo'], ar: ['بدء', 'ابدأ', 'شغلانة'] },
  steps: [
    { shot: 'job', anchor: 'tech.job.start', text: { en: 'Tap **[[tech.startWork]]**.', ar: 'اضغط **[[tech.startWork]]**.' } },
    {
      shot: 'running', anchor: 'tech.job.status', note: 'info',
      text: {
        en: 'The job now shows **[[woStatus.InProgress]]**. It syncs when you are back online.',
        ar: 'يظهر الأمر الآن **[[woStatus.InProgress]]**، ويُرسل عند عودة الاتصال.',
      },
    },
  ],
  related: ['tech-hold-job', 'tech-complete'],
  capture: {
    user: 'technician',
    fixtures: { job: 'open-assigned-job' },
    start: '/tech/jobs/{job}',
    shots: [
      { id: 'job', do: [['wait', 'tech.job.start']] },
      { id: 'running', do: [['click', 'tech.job.start'], ['wait', 'tech.job.status']] },
    ],
  },
}) as Record<string, any>;

const check = (g: unknown, path = PATH) => validateGuide(g, path);
const edit = (fn: (g: Record<string, any>) => void) => { const g = example(); fn(g); return check(g); };

describe('guide validation', () => {
  it('accepts the spec example', () => {
    expect(check(example())).toEqual([]);
  });

  it('refuses something that is not an object', () => {
    expect(check(null)).toEqual([`${PATH}: is not an object`]);
    expect(check([])).toEqual([`${PATH}: is not an object`]);
  });

  it('reports every missing required field, starting with the file path', () => {
    for (const field of GUIDE_REQUIRED) {
      const msgs = edit((g) => { delete g[field]; });
      expect(msgs.some((m) => m === `${PATH}: ${field} is missing`), field).toBe(true);
      expect(msgs.every((m) => m.startsWith(`${PATH}: `)), field).toBe(true);
    }
  });

  it('keeps the schema and the validator in step', () => {
    expect([...schema.required].sort()).toEqual([...GUIDE_REQUIRED].sort());
    for (const f of GUIDE_REQUIRED) expect(Object.keys(schema.properties), f).toContain(f);
    expect(schema.$schema).toBe('https://json-schema.org/draft/2020-12/schema');
    expect(schema.properties.schema.const).toBe(1);
  });

  describe('ids and enumerations', () => {
    it('refuses an id that differs from the file name', () => {
      expect(edit((g) => { g.id = 'tech-start-work'; })).toEqual([`${PATH}: id 'tech-start-work' is not the file name 'tech-start-job'`]);
    });
    it('refuses a bad id and an id over 40 characters', () => {
      expect(check(Object.assign(example(), { id: 'Tech_Start' }), 'x/Tech_Start.json')).toEqual(['x/Tech_Start.json: id \'Tech_Start\' does not match ' + GUIDE_ID_RE]);
      const long = 'tech-' + 'a'.repeat(40);
      expect(check(Object.assign(example(), { id: long }), `x/${long}.json`).some((m) => m.includes('id is 45 characters; the limit is 40'))).toBe(true);
    });
    it('refuses an unknown kind, device, role and a bad since', () => {
      expect(edit((g) => { g.kind = 'guide'; })).toEqual([`${PATH}: kind 'guide' is not one of start, learn, task`]);
      expect(edit((g) => { g.device = 'tablet'; })).toEqual([`${PATH}: device 'tablet' is not one of phone, desktop`]);
      expect(edit((g) => { g.roles = []; })).toEqual([`${PATH}: roles is empty`]);
      expect(edit((g) => { g.roles = ['technician', 'boss']; })).toEqual([`${PATH}: roles[1] 'boss' is not a role`]);
      expect(edit((g) => { g.since = '0.43'; })).toEqual([`${PATH}: since '0.43' is not a version like 0.43.0`]);
    });
  });

  describe('routes', () => {
    it('refuses a route that does not start with a slash', () => {
      expect(edit((g) => { g.routes = ['tech/jobs/:id']; })).toEqual([`${PATH}: routes[0] 'tech/jobs/:id' does not start with /`]);
    });
    it('refuses routes that are not a list (carry-over 4)', () => {
      expect(edit((g) => { g.routes = '/tech/jobs/:id'; })).toEqual([`${PATH}: routes is not an array`]);
      expect(edit((g) => { g.routes = { 0: '/tech' }; })).toEqual([`${PATH}: routes is not an array`]);
      expect(edit((g) => { g.routes = null; })).toEqual([`${PATH}: routes is not an array`]);
    });
    it('refuses empty routes unless the capture user is none (D8)', () => {
      expect(edit((g) => { g.routes = []; })).toEqual([`${PATH}: routes is empty; only a guide captured as user none may have no routes`]);
      expect(edit((g) => { g.routes = []; g.capture.user = 'none'; })).toEqual([]);
    });
    it('allows offline only on phone guides', () => {
      expect(edit((g) => { g.device = 'desktop'; })).toEqual([`${PATH}: offline is only for phone guides`]);
      expect(edit((g) => { g.device = 'desktop'; delete g.offline; })).toEqual([]);
    });
    it('needs doItNow to start with a slash', () => {
      expect(edit((g) => { g.doItNow = 'tech'; })).toEqual([`${PATH}: doItNow 'tech' does not start with /`]);
    });
  });

  describe('text', () => {
    it('refuses a title of 61 English characters, and says so with the numbers', () => {
      expect(edit((g) => { g.title.en = 'a'.repeat(61); })).toEqual([`${PATH}: title.en is 61 characters; the limit is 60`]);
      expect(edit((g) => { g.title.en = 'a'.repeat(60); })).toEqual([]);
      expect(edit((g) => { g.title.ar = 'ب'.repeat(71); })).toEqual([`${PATH}: title.ar is 71 characters; the limit is 70`]);
    });
    it('holds the summary, step and keyword limits', () => {
      expect(edit((g) => { g.summary.en = 'a'.repeat(181); })).toEqual([`${PATH}: summary.en is 181 characters; the limit is 180`]);
      expect(edit((g) => { g.steps[0].text.ar = 'ب'.repeat(221); })).toEqual([`${PATH}: steps[0].text.ar is 221 characters; the limit is 220`]);
      expect(edit((g) => { g.keywords.en = Array.from({ length: 13 }, (_, i) => `k${i}`); })).toEqual([`${PATH}: keywords.en has 13 entries; the limit is 12`]);
    });
    it('refuses a missing or empty Arabic step text', () => {
      expect(edit((g) => { g.steps[0].text.ar = ''; })).toEqual([`${PATH}: steps[0].text.ar is empty`]);
      expect(edit((g) => { delete g.steps[1].text.ar; })).toEqual([`${PATH}: steps[1].text.ar is empty`]);
      expect(edit((g) => { g.summary.en = '   '; })).toEqual([`${PATH}: summary.en is empty`]);
    });
    it('needs keywords in both languages', () => {
      expect(edit((g) => { g.keywords.ar = []; })).toEqual([`${PATH}: keywords.ar is empty`]);
      expect(edit((g) => { delete g.keywords.ar; })).toEqual([`${PATH}: keywords.ar is empty`]);
    });
    it('refuses HTML, links, line breaks and malformed markup', () => {
      expect(edit((g) => { g.steps[0].text.en = 'Tap <b>Start</b>.'; })).toEqual([`${PATH}: steps[0].text.en contains < or >`]);
      expect(edit((g) => { g.steps[0].text.en = 'Tap\nStart.'; })).toEqual([`${PATH}: steps[0].text.en has a line break`]);
      expect(edit((g) => { g.steps[0].text.en = 'See [more](x).'; })).toEqual([`${PATH}: steps[0].text.en contains ](`]);
      expect(edit((g) => { g.steps[0].text.en = 'See https://x.y.'; })).toEqual([`${PATH}: steps[0].text.en contains http`]);
      expect(edit((g) => { g.steps[0].text.en = 'Tap **Start.'; })).toEqual([`${PATH}: steps[0].text.en has an unpaired **`]);
      expect(edit((g) => { g.steps[0].text.en = 'Tap [[tech start]].'; })).toEqual([`${PATH}: steps[0].text.en has a [[label]] that is not [[key]]`]);
      expect(edit((g) => { g.steps[0].text.en = 'Tap [[tech.start.'; })).toEqual([`${PATH}: steps[0].text.en has a [[label]] that is not [[key]]`]);
      expect(edit((g) => { g.title.en = 'Start <i>x</i>'; })).toEqual([`${PATH}: title.en contains < or >`]);
      expect(edit((g) => { g.keywords.en = ['a\nb']; })).toEqual([`${PATH}: keywords.en[0] has a line break`]);
    });
    it('keeps keywords plain words: no [[label]] and no ** (search reads them as typed; carry-over 4)', () => {
      const plain = `has [[ ]] or ** marks; keywords are plain words`;
      expect(edit((g) => { g.keywords.en = ['start', '[[tech.start]]']; })).toEqual([`${PATH}: keywords.en[1] ${plain}`]);
      expect(edit((g) => { g.keywords.ar = ['**بدء**']; })).toEqual([`${PATH}: keywords.ar[0] ${plain}`]);
      expect(edit((g) => { g.keywords.en = ['[[tech start']; })).toEqual([`${PATH}: keywords.en[0] ${plain}`]);
      expect(edit((g) => { g.keywords.en = ['<b>x</b>', 'x**']; })).toEqual([`${PATH}: keywords.en[0] contains < or >`, `${PATH}: keywords.en[1] ${plain}`]);
      expect(edit((g) => { g.keywords.en = ['C++ pump', 'a*b', '[x]']; })).toEqual([]);
    });
    it('allows keys with dots, dashes and underscores', () => {
      expect(edit((g) => { g.steps[0].text.en = 'Tap **[[a.b-c_d9]]**.'; })).toEqual([]);
    });
  });

  describe('steps', () => {
    it('needs 1 to 7 steps', () => {
      expect(edit((g) => { g.steps = []; })).toEqual([`${PATH}: steps is empty`]);
      // Carry-over 4: steps that are not a list say so, not "is empty".
      expect(edit((g) => { g.steps = { text: g.steps[0].text }; })).toEqual([`${PATH}: steps is not an array`]);
      expect(edit((g) => { g.steps = 'Tap Start.'; })).toEqual([`${PATH}: steps is not an array`]);
      expect(edit((g) => { g.steps = Array.from({ length: 8 }, () => ({ ...g.steps[0] })); })).toEqual([`${PATH}: steps has 8 entries; the limit is 7`]);
      expect(LIMITS.steps).toBe(7);
    });
    it('needs a shot or shot null with a reason', () => {
      expect(edit((g) => { delete g.steps[0].shot; })).toEqual([`${PATH}: steps[0].shot is missing; use a shot id, or null with a noShot reason`]);
      expect(edit((g) => { g.steps[0].shot = null; })).toEqual([`${PATH}: steps[0].noShot is missing; a step with shot null needs a reason`]);
      expect(edit((g) => { g.steps[0].shot = null; g.steps[0].noShot = 'too short'; })).toEqual([`${PATH}: steps[0].noShot 'too short' is shorter than 15 characters`]);
      expect(edit((g) => { g.steps[0].shot = null; g.steps[0].noShot = 'nospacesinthisreasonatall'; })).toEqual([`${PATH}: steps[0].noShot has no space; write a sentence`]);
      expect(edit((g) => { g.steps[0].shot = null; g.steps[0].noShot = 'The system prompt is not in a browser.'; })).toEqual([]);
    });
    it('needs the shot to be a shot id of this guide', () => {
      expect(edit((g) => { g.steps[0].shot = 'nope'; })).toEqual([`${PATH}: steps[0].shot 'nope' is not a shot of capture.shots`]);
    });
    it('checks the anchor and the note', () => {
      expect(edit((g) => { g.steps[0].anchor = 'Tech.Job'; })).toEqual([`${PATH}: steps[0].anchor 'Tech.Job' does not match ${ANCHOR_RE}`]);
      expect(edit((g) => { delete g.steps[0].anchor; })).toEqual([]);
      expect(edit((g) => { g.steps[1].note = 'danger'; })).toEqual([`${PATH}: steps[1].note 'danger' is not one of info, tip, warning`]);
    });
  });

  describe('capture', () => {
    it('refuses an unknown capture user', () => {
      expect(edit((g) => { g.capture.user = 'owner'; })).toEqual([`${PATH}: capture.user 'owner' is not one of admin, engineer, technician, storekeeper, requester, none`]);
    });
    it('refuses a shot id that is not lower-case words', () => {
      expect(edit((g) => { g.capture.shots[0].id = 'Job_1'; g.steps[0].shot = 'Job_1'; })).toEqual([`${PATH}: capture.shots[0].id 'Job_1' does not match ${SHOT_ID_RE}`]);
      expect(edit((g) => { g.capture.shots[0].id = 'job-1'; g.steps[0].shot = 'job-1'; })).toEqual([]);
    });
    it('refuses repeated shot ids', () => {
      expect(edit((g) => { g.capture.shots[1].id = 'job'; g.steps[1].shot = 'job'; })).toEqual([`${PATH}: capture.shots[1].id 'job' is used twice`]);
    });
    it('refuses an action that does not exist', () => {
      expect(edit((g) => { g.capture.shots[1].do[0] = ['tap', 'x']; })).toEqual([`${PATH}: capture.shots[1].do[0] 'tap' is not an action`]);
    });
    it('refuses the wrong number of arguments', () => {
      expect(edit((g) => { g.capture.shots[0].do[0] = ['fill', 'a.b']; })).toEqual([`${PATH}: capture.shots[0].do[0] 'fill' takes 2 arguments, not 1`]);
      expect(edit((g) => { g.capture.shots[0].do[0] = ['back', 'x']; })).toEqual([`${PATH}: capture.shots[0].do[0] 'back' takes 0 arguments, not 1`]);
      expect(edit((g) => { g.capture.shots[0].do[0] = ['back']; })).toEqual([]);
    });
    it('refuses an action that is not an array', () => {
      expect(edit((g) => { g.capture.shots[0].do[0] = 'click'; })).toEqual([`${PATH}: capture.shots[0].do[0] is not an action list like ['click', 'anchor']`]);
    });
    it('checks that anchor arguments are anchors', () => {
      expect(edit((g) => { g.capture.shots[0].do[0] = ['click', 'Tech.Job']; })).toEqual([`${PATH}: capture.shots[0].do[0] anchor 'Tech.Job' does not match ${ANCHOR_RE}`]);
      expect(edit((g) => { g.capture.shots[0].do[0] = ['fill', 'Bad', 'x']; })).toEqual([`${PATH}: capture.shots[0].do[0] anchor 'Bad' does not match ${ANCHOR_RE}`]);
    });
    it('takes gone (Task 15 fix): one anchor, waited on until it has left the screen', () => {
      expect(edit((g) => { g.capture.shots[0].do[0] = ['gone', 'tech.tools.return-save']; })).toEqual([]);
      expect(edit((g) => { g.capture.shots[0].do[0] = ['gone', 'Bad']; })).toEqual([`${PATH}: capture.shots[0].do[0] anchor 'Bad' does not match ${ANCHOR_RE}`]);
      expect(edit((g) => { g.capture.shots[0].do[0] = ['gone']; })).toEqual([`${PATH}: capture.shots[0].do[0] 'gone' takes 1 argument, not 0`]);
    });
    it('types the arguments that are not anchors', () => {
      expect(edit((g) => { g.capture.shots[0].do[0] = ['offline', 'yes']; })).toEqual([`${PATH}: capture.shots[0].do[0] 'offline' needs true or false`]);
      expect(edit((g) => { g.capture.shots[0].do[0] = ['offline', true]; })).toEqual([]);
      expect(edit((g) => { g.capture.shots[0].do[0] = ['goto', '']; })).toEqual([`${PATH}: capture.shots[0].do[0] 'goto' needs a text argument`]);
      expect(edit((g) => { g.capture.shots[0].do[0] = ['goto', '/tech']; })).toEqual([]);
    });
    it('checks the crop', () => {
      expect(edit((g) => { g.capture.shots[0].crop = 'wide'; })).toEqual([`${PATH}: capture.shots[0].crop 'wide' is not main, page, drawer, modal or region:<anchor>`]);
      expect(edit((g) => { g.capture.shots[0].crop = 'region:Bad'; })).toEqual([`${PATH}: capture.shots[0].crop 'region:Bad' is not main, page, drawer, modal or region:<anchor>`]);
      for (const crop of ['main', 'page', 'drawer', 'modal', 'region:tech.job.card']) expect(edit((g) => { g.capture.shots[0].crop = crop; }), crop).toEqual([]);
    });
    it('checks the script path', () => {
      expect(edit((g) => { g.capture.script = 'scenarios/tech-start-job.mjs'; })).toEqual([]);
      expect(edit((g) => { g.capture.script = '../x.mjs'; })).toEqual([`${PATH}: capture.script '../x.mjs' does not match ^scenarios/[a-z0-9-]+\\.mjs$`]);
    });
    it('needs a start and fixtures that are texts', () => {
      expect(edit((g) => { g.capture.start = ''; })).toEqual([`${PATH}: capture.start is empty`]);
      expect(edit((g) => { g.capture.fixtures = { job: 3 }; })).toEqual([`${PATH}: capture.fixtures.job is not a fixture name`]);
    });
  });

  describe('fill and select text (E41)', () => {
    const withAction = (a: unknown) => edit((g) => { g.capture.shots[0].do[0] = a; });
    it('takes a bilingual text', () => {
      expect(withAction(['fill', 'x.y', { en: 'Pump leaking', ar: 'تسريب في المضخة' }])).toEqual([]);
    });
    it('refuses an empty side of a bilingual text', () => {
      expect(withAction(['fill', 'x.y', { en: 'a', ar: '' }])).toEqual([`${PATH}: capture.shots[0].do[0] text.ar is empty`]);
      expect(withAction(['select', 'x.y', { en: '', ar: 'ب' }])).toEqual([`${PATH}: capture.shots[0].do[0] text.en is empty`]);
    });
    it('takes a label token and a fixture value in a string', () => {
      expect(withAction(['select', 'x.y', '[[priority.High]]'])).toEqual([]);
      expect(withAction(['fill', 'x.y', '{email}'])).toEqual([]);
      expect(withAction(['fill', 'x.y', { en: '[[priority.High]] {name}', ar: '[[priority.High]]' }])).toEqual([]);
    });
    it('refuses any other third argument', () => {
      const bad = `${PATH}: capture.shots[0].do[0] text is not a string or { en, ar }`;
      expect(withAction(['fill', 'x.y', 3])).toEqual([bad]);
      expect(withAction(['fill', 'x.y', { en: 'a', ar: 'b', fr: 'c' }])).toEqual([bad]);
      expect(withAction(['fill', 'x.y', ['a']])).toEqual([bad]);
      expect(withAction(['fill', 'x.y', null])).toEqual([bad]);
      expect(withAction(['fill', 'x.y', ''])).toEqual([`${PATH}: capture.shots[0].do[0] text is empty`]);
    });
    it('checks the form of a label token in the text', () => {
      expect(withAction(['fill', 'x.y', '[[a b]]'])).toEqual([`${PATH}: capture.shots[0].do[0] text has a [[label]] that is not [[key]]`]);
      expect(withAction(['fill', 'x.y', { en: 'a', ar: '[[a b]]' }])).toEqual([`${PATH}: capture.shots[0].do[0] text.ar has a [[label]] that is not [[key]]`]);
    });
  });

  describe('related', () => {
    it('holds 5 ids that look like guide ids', () => {
      expect(edit((g) => { g.related = ['a-b', 'a-c', 'a-d', 'a-e', 'a-f', 'a-g']; })).toEqual([`${PATH}: related has 6 entries; the limit is 5`]);
      expect(edit((g) => { g.related = ['Bad Id']; })).toEqual([`${PATH}: related[0] 'Bad Id' does not match ${GUIDE_ID_RE}`]);
      expect(edit((g) => { g.related = []; })).toEqual([]);
    });
  });

  it('knows the actions and which of them change data', () => {
    expect(Object.keys(ACTIONS).sort()).toEqual(['back', 'check', 'click', 'fill', 'gone', 'goto', 'offline', 'open', 'press', 'scan', 'scroll', 'select', 'sign', 'tab', 'wait']);
    expect(ACTIONS.fill).toBe(2);
    expect(ACTIONS.back).toBe(0);
    expect(MUTATING).toEqual(['click', 'fill', 'select', 'check', 'sign', 'scan', 'press']);
  });
});

describe("What's new validation", () => {
  const file = () => ({
    version: '0.43.0', date: '2026-12-07',
    items: [{ roles: ['technician'], title: { en: 'Help', ar: 'المساعدة' }, text: { en: 'Guides.', ar: 'أدلة.' }, guide: 'help-use-help' }],
  }) as Record<string, any>;
  const w = (fn: (f: Record<string, any>) => void, name = '0.43.0.json') => { const f = file(); fn(f); return validateWhatsNew(f, name); };

  it('accepts a good file', () => { expect(validateWhatsNew(file(), '0.43.0.json')).toEqual([]); });
  it('refuses a file name that is not <version>.json', () => {
    expect(validateWhatsNew(file(), '0.43.json')).toEqual(["0.43.json: file name is not <version>.json with a version like 0.43.0"]);
    expect(validateWhatsNew(file(), '0.44.0.json')).toEqual(["0.44.0.json: version '0.43.0' is not the file name's version 0.44.0"]);
  });
  it('needs a date like YYYY-MM-DD', () => {
    expect(w((f) => { f.date = '2026-02-31'; })).toEqual(["0.43.0.json: date '2026-02-31' is not YYYY-MM-DD"]);
    expect(w((f) => { f.date = '2028-02-29'; })).toEqual([]);
    expect(w((f) => { f.date = '7 Dec 2026'; })).toEqual(["0.43.0.json: date '7 Dec 2026' is not YYYY-MM-DD"]);
  });
  it('needs 1 to 8 items', () => {
    expect(w((f) => { f.items = Array.from({ length: 9 }, () => ({ ...file().items[0] })); })).toEqual(['0.43.0.json: items has 9 entries; the limit is 8']);
    expect(w((f) => { f.items = []; })).toEqual(['0.43.0.json: items is empty']);
  });
  it('needs both languages in title and text, within the limits', () => {
    expect(w((f) => { delete f.items[0].title.ar; })).toEqual(['0.43.0.json: items[0].title.ar is empty']);
    expect(w((f) => { f.items[0].title.en = 'a'.repeat(71); })).toEqual(['0.43.0.json: items[0].title.en is 71 characters; the limit is 70']);
    expect(w((f) => { f.items[0].text.ar = 'ب'.repeat(241); })).toEqual(['0.43.0.json: items[0].text.ar is 241 characters; the limit is 240']);
  });
  it('needs known roles and a guide id that looks right', () => {
    expect(w((f) => { f.items[0].roles = []; })).toEqual(['0.43.0.json: items[0].roles is empty']);
    expect(w((f) => { f.items[0].guide = 'Nope'; })).toEqual([`0.43.0.json: items[0].guide 'Nope' does not match ${GUIDE_ID_RE}`]);
    expect(w((f) => { delete f.items[0].guide; })).toEqual([]);
  });
});

describe('modules, paths, allowlist and manifest validation', () => {
  const mod = (over: Record<string, unknown> = {}) => ({ key: 'assets', icon: 'IconBuildingFactory', title: { en: '[[nav.assets]]', ar: '[[nav.assets]]' }, text: { en: 'What it is for.', ar: 'لماذا هي.' }, ...over });

  it('accepts modules and checks unique keys', () => {
    expect(validateModules([mod(), mod({ key: 'settings', anyOf: ['settings.manage'] })])).toEqual([]);
    expect(validateModules([mod(), mod()])).toEqual(["modules.json: modules[1].key 'assets' is used twice"]);
  });
  it('needs both languages, an icon and an anyOf array of codes', () => {
    expect(validateModules([mod({ text: { en: 'x', ar: '' } })])).toEqual(['modules.json: modules[0].text.ar is empty']);
    expect(validateModules([mod({ title: { en: 'x' } })])).toEqual(['modules.json: modules[0].title.ar is empty']);
    expect(validateModules([mod({ icon: '' })])).toEqual(['modules.json: modules[0].icon is empty']);
    expect(validateModules([mod({ anyOf: 'assets.view' })])).toEqual(['modules.json: modules[0].anyOf is not an array of permission codes']);
    expect(validateModules([mod({ anyOf: [''] })])).toEqual(['modules.json: modules[0].anyOf is not an array of permission codes']);
    expect(validateModules({})).toEqual(['modules.json: is not an array']);
  });

  it('checks the four paths', () => {
    const ok = { technician: ['start-technician'], engineer: [], storekeeper: [], admin: [] };
    expect(validatePaths(ok)).toEqual([]);
    expect(validatePaths({ ...ok, requester: [] })).toEqual(["paths.json: key 'requester' is not a path; the keys are technician, engineer, storekeeper, admin"]);
    expect(validatePaths({ technician: [], engineer: [], storekeeper: [] })).toEqual(['paths.json: admin is missing']);
    expect(validatePaths({ ...ok, admin: ['Bad Id'] })).toEqual([`paths.json: admin[0] 'Bad Id' does not match ${GUIDE_ID_RE}`]);
    expect(validatePaths({ ...ok, admin: 'x' })).toEqual(['paths.json: admin is not an array of guide ids']);
  });

  it('checks the allowlist entries (their reasons are checkScreens\', in guard.ts)', () => {
    expect(validateAllowlist([{ screen: '/login', reason: 'A redirect with nothing to explain.' }])).toEqual([]);
    expect(validateAllowlist([{ screen: '/login', reason: 'too short' }])).toEqual([]);
    expect(validateAllowlist([{ screen: '*', reason: 'A fallback with nothing to explain.' }])).toEqual(["allowlist.json: [0].screen '*' does not start with /"]);
    expect(validateAllowlist([{ screen: 'login', reason: 'A redirect with nothing to explain.' }])).toEqual(["allowlist.json: [0].screen 'login' does not start with /"]);
    expect(validateAllowlist([{ screen: '/a', reason: 'A reason that is long enough.' }, { screen: '/a', reason: 'A reason that is long enough.' }])).toEqual(["allowlist.json: [1].screen '/a' is listed twice"]);
  });

  it('checks a manifest', () => {
    const entry = { file: 'phone/tech-start-job/job.webp', w: 360, h: 780, scale: 2, boxes: { 'tech.job.start': [10, 20, 100, 40] }, raw: 'a'.repeat(64) };
    const ok = { version: '0.43.0', frozenAt: '2026-05-12T07:00:00Z', shots: { 'tech-start-job/job': entry } };
    expect(validateManifest(ok, 'en')).toEqual([]);
    expect(validateManifest({ version: '0.0.0', frozenAt: '2026-05-12T07:00:00Z', shots: {} }, 'ar')).toEqual([]);
    expect(validateManifest({ ...ok, version: '1' }, 'en')).toEqual(["shots/en.json: version '1' is not a version like 0.43.0"]);
    expect(validateManifest({ ...ok, shots: { 'tech-start-job/job': { ...entry, file: 'x.webp' } } }, 'ar')).toEqual(["shots/ar.json: shots['tech-start-job/job'].file 'x.webp' is not <device>/tech-start-job/job.webp"]);
    expect(validateManifest({ ...ok, shots: { 'tech-start-job/job': { ...entry, boxes: { Bad: [1, 2, 3, 4] } } } }, 'en')).toEqual([`shots/en.json: shots['tech-start-job/job'].boxes anchor 'Bad' does not match ${ANCHOR_RE}`]);
    expect(validateManifest({ ...ok, shots: { 'tech-start-job/job': { ...entry, boxes: { 'a.b': [1, 2, 3] } } } }, 'en')).toEqual(["shots/en.json: shots['tech-start-job/job'].boxes['a.b'] is not [x, y, w, h]"]);
    expect(validateManifest({ ...ok, shots: { 'nokey': entry } }, 'en')).toEqual(["shots/en.json: shots key 'nokey' is not <guideId>/<shotId>"]);
    expect(validateManifest({ ...ok, shots: { 'tech-start-job/job': { ...entry, raw: 'zz' } } }, 'en')).toEqual(["shots/en.json: shots['tech-start-job/job'].raw is not a sha256"]);
  });
});
