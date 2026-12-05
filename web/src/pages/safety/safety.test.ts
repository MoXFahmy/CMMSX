import { createElement } from 'react';
import { describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import { renderSeeded } from '@/test/render';
import { ENERGY_TYPES, LOCK_TYPES, PERMIT_ANSWERS, PERMIT_SIGNATURE_ROLES, PERMIT_STATUSES, VERIFY_METHODS, type PlanItem, type SafetySuggestion } from '@/api/types';
import { addedByLine, addSuggested, enumLabel, gasLimitLabel, nextPointCodes, planOf, precautionLines, startUnticked, type SuggestClient } from './safety';
import { PlanPanel } from './PlanPanel';
import { SuggestChoices, suggestionRows, visibleSuggestion } from './SuggestDialog';

const tEn = i18n.getFixedT('en');
const tAr = i18n.getFixedT('ar');
const at = (tree: unknown, path: string): unknown => path.split('.').reduce<unknown>((o, k) => (o as Record<string, unknown> | undefined)?.[k], tree);

describe('gas limits (0.40.0)', () => {
  const r = (min: number | null, max: number | null, unit: string) => ({ name: 'X', nameAr: null, unit, min, max });
  it('shows a range, a highest and a lowest limit', () => {
    expect(gasLimitLabel(r(19.5, 23.5, '%vol'))).toBe('19.5–23.5 %vol');
    expect(gasLimitLabel(r(null, 10, '%LEL'))).toBe('≤ 10 %LEL');
    expect(gasLimitLabel(r(5, null, 'ppm'))).toBe('≥ 5 ppm');
  });
  it('drops trailing zeros and says nothing for no limit', () => {
    expect(gasLimitLabel(r(19.5, 23.5, ''))).toBe('19.5–23.5');
    expect(gasLimitLabel(r(null, 10.0, 'ppm'))).toBe('≤ 10 ppm');
    expect(gasLimitLabel(r(null, null, 'ppm'))).toBe('');
  });
});

describe('precautions', () => {
  it('are one per line, trimmed, without blank lines', () => {
    expect(precautionLines('a\n\n b ')).toEqual(['a', 'b']);
    expect(precautionLines('a\r\nb')).toEqual(['a', 'b']);
    expect(precautionLines(null)).toEqual([]);
  });
});

describe('safety words (0.40.0)', () => {
  const groups: [string, readonly string[]][] = [
    ['safety.energy', ENERGY_TYPES], ['safety.lock', LOCK_TYPES], ['safety.verify', VERIFY_METHODS],
    ['permitStatus', PERMIT_STATUSES], ['permitAnswer', PERMIT_ANSWERS], ['permitSignatureRole', PERMIT_SIGNATURE_ROLES],
  ];
  it.each(groups)('%s has every value in both languages', (path, values) => {
    for (const v of values) {
      expect(at(en, `${path}.${v}`), `en ${path}.${v}`).toBeTruthy();
      expect(at(ar, `${path}.${v}`), `ar ${path}.${v}`).toBeTruthy();
    }
  });
  it('labels an energy, a lock and a check method in the reader\'s language', () => {
    expect(enumLabel('energy', 'Electrical', tEn)).toBe('Electrical');
    expect(enumLabel('lock', 'BreakerLock', tAr)).toBe('قفل القاطع');
    expect(enumLabel('verify', 'TryStart', tEn)).toBe('Try to start');
  });
  it('has the new hold reason in both languages', () => {
    expect(tEn('holdReason.WaitingForPermit')).toBe('Waiting for a permit');
    expect(at(ar, 'holdReason.WaitingForPermit')).toBeTruthy();
  });
  it('has the settings tab, the e-mail events and the record types in both languages', () => {
    for (const l of [en, ar]) {
      expect(at(l, 'settings.safety')).toBeTruthy();
      for (const k of ['permit_suspended', 'permit_ending']) {
        expect(at(l, `email.events.${k}.label`)).toBeTruthy();
        expect(at(l, `email.events.${k}.description`)).toBeTruthy();
      }
      for (const k of ['Hazard', 'PermitType', 'IsolationPoint', 'Permit']) expect(at(l, `activity.types.${k}`)).toBeTruthy();
    }
    expect(at(en, 'email.events.permit_suspended.label')).toBe('Permit suspended');
    expect(at(en, 'email.events.permit_ending.label')).toBe('Permit ending soon');
  });
});

describe('who added a plan item', () => {
  it('says "AI suggested · added by" for an item the AI proposed, in both languages', () => {
    const item = { fromAi: true, addedByName: 'Sara' };
    expect(addedByLine(item, tEn)).toBe('AI suggested · added by Sara');
    expect(addedByLine(item, tAr)).toContain('Sara');
    expect(addedByLine(item, tAr)).not.toBe(addedByLine(item, tEn));
  });
  it('says "Added by" for a person\'s own and nothing when nobody is recorded', () => {
    expect(addedByLine({ fromAi: false, addedByName: 'Omar' }, tEn)).toBe('Added by Omar');
    expect(addedByLine({ fromAi: false, addedByName: null }, tEn)).toBe('');
    expect(addedByLine({ fromAi: true, addedByName: null }, tEn)).toBe('AI suggested');
  });
});

describe('new isolation point codes', () => {
  it('continue after the highest IP number the site has', () => {
    expect(nextPointCodes([], 2)).toEqual(['IP-001', 'IP-002']);
    expect(nextPointCodes(['IP-007', 'MCC-1', 'ip-003'], 2)).toEqual(['IP-008', 'IP-009']);
  });
});

const item = (over: Partial<PlanItem>): PlanItem => ({
  id: 'i1', sequence: 1, kind: 'isolationPoint', hazardId: null, permitTypeId: null, isolationPointId: 'p1', code: 'IP-001', name: 'Main breaker', isActive: true,
  fromAi: false, addedByName: null, onAnotherSite: false, usedBy: [], ...over,
});

describe('the plan panel (0.40.0)', () => {
  const show = (items: PlanItem[], canEdit = true) => renderSeeded(createElement(PlanPanel, { owner: 'asset', id: 'a1', siteId: 's1', canEdit }), [[['safety-plan', 'asset', 'a1'], { items }]]);
  it('marks a point left on another site and names the live permits that use a point', () => {
    const html = show([item({ onAnotherSite: true }), item({ id: 'i2', sequence: 2, code: 'IP-002', usedBy: ['PTW-00012', 'PTW-00015'] })]);
    expect(html).toContain('On another site');
    expect(html).toContain('IP-001 · Main breaker');
    expect(html).toContain('Used by live permits: PTW-00012, PTW-00015');
  });
  it('shows who added an item, and no remove or add buttons to a reader', () => {
    const html = show([item({ fromAi: true, addedByName: 'Sara' })], false);
    expect(html).toContain('AI suggested · added by Sara');
    expect(html).not.toContain('aria-label="Delete"');
    expect(html).not.toContain('New isolation point');
  });
  it('offers the pickers and New isolation point to an editor', () => {
    const html = show([]);
    expect(html).toContain('New isolation point');
    expect(html).toContain('Add a hazard');
  });
  it('keeps a plan\'s items in order by kind', () => {
    expect(planOf([item({ id: 'b', sequence: 2 }), item({ id: 'a', sequence: 1 }), item({ id: 'h', kind: 'hazard' })], 'isolationPoint').map((i) => i.id)).toEqual(['a', 'b']);
  });
});

describe('the AI suggestion (0.40.0)', () => {
  const suggestion: SafetySuggestion = {
    hazards: [{ id: 'h1', code: 'ELEC', name: 'Electricity', reason: 'The pump is driven by a 400 V motor.' }],
    permitTypes: [{ id: 't1', code: 'ELEC', name: 'Electrical work', reason: 'The motor must be opened.' }],
    points: [{ id: 'p1', code: 'IP-001', where: 'Main breaker', reason: 'It feeds the pump.' }],
    newPoints: [{ where: 'Isolating valve on the suction line', energyType: 'Process', lockType: 'ValveLock', verifyMethod: 'BleedPoint', reason: 'No listed point covers the pipework.' }],
  };
  const html = renderSeeded(createElement(SuggestChoices, { suggestion, ticked: startUnticked(suggestionRows(suggestion)), onToggle: () => undefined }), []);
  it('starts every row unticked', () => {
    expect(startUnticked(suggestionRows(suggestion)).size).toBe(0);
    expect(html.match(/type="checkbox"/g)?.length).toBe(4);
    expect(html).not.toContain('checked=""');
  });
  it('shows the reason for each row and what a new point would be', () => {
    for (const reason of ['400 V motor', 'must be opened', 'It feeds the pump', 'No listed point covers the pipework']) expect(html).toContain(reason);
    expect(html).toContain('Isolating valve on the suction line');
    expect(html).toContain('Valve lock');
    expect(html).toContain('Bleed point');
  });
  it('says so when there is nothing to suggest', () => {
    expect(renderSeeded(createElement(SuggestChoices, { suggestion: { hazards: [], permitTypes: [], points: [], newPoints: [] }, ticked: new Set<string>(), onToggle: () => undefined }), []))
      .toContain('The assistant has nothing to suggest for this.');
  });
});

describe('"Add ticked" (0.40.0)', () => {
  const suggestion: SafetySuggestion = {
    hazards: [{ id: 'h1', code: 'ELEC', name: 'Electricity', reason: 'r' }],
    permitTypes: [{ id: 't1', code: 'ELEC', name: 'Electrical work', reason: 'r' }],
    points: [{ id: 'p1', code: 'IP-001', where: 'Main breaker', reason: 'r' }],
    newPoints: [
      { where: 'Suction valve', energyType: 'Process', lockType: 'ValveLock', verifyMethod: 'BleedPoint', reason: 'r' },
      { where: 'Discharge valve', energyType: 'Process', lockType: 'ValveLock', verifyMethod: 'BleedPoint', reason: 'r' },
    ],
  };
  /** A fake server: the site's points, what was posted, and an items post that fails the first `failItems` times. */
  const fake = (points: { id: string; code: string; where: string; isActive?: boolean }[], failItems = 0) => {
    const posts: { path: string; body: unknown }[] = [];
    let failures = failItems;
    const client: SuggestClient = {
      get: async <T,>() => points.map((p) => ({ isActive: true, ...p })) as T,
      post: async <T,>(path: string, body?: unknown) => {
        posts.push({ path, body });
        if (path === '/isolation-points') {
          const b = body as { code: string; where: string };
          const made = { id: `new-${b.code}`, code: b.code, where: b.where, isActive: true };
          points.push(made);
          return made as T;
        }
        if (failures-- > 0) throw new Error('Refused');
        return { held: true } as T;
      },
    };
    return { client, posts };
  };
  const target = { itemsPath: '/work-orders/w1/safety-items', siteId: 's1', assetId: 'a1' };

  it('makes the ticked new points first, with the next free codes on the site, then adds every ticked row as AI suggested', async () => {
    const { client, posts } = fake([{ id: 'p1', code: 'IP-001', where: 'Main breaker' }, { id: 'p7', code: 'IP-007', where: 'Old valve', isActive: false }]);
    const r = await addSuggested(client, suggestion, ['hazard:h1', 'type:t1', 'point:p1', 'new:0', 'new:1'], target, new Map(), 'no site');
    expect(posts.map((p) => p.path)).toEqual(['/isolation-points', '/isolation-points', '/work-orders/w1/safety-items']);
    expect(posts.slice(0, 2).map((p) => (p.body as { code: string; fromAi: boolean; siteId: string; assetId: string }))).toEqual([
      expect.objectContaining({ code: 'IP-008', where: 'Suction valve', fromAi: true, siteId: 's1', assetId: 'a1' }),
      expect.objectContaining({ code: 'IP-009', where: 'Discharge valve', fromAi: true }),
    ]);
    expect(posts[2].body).toEqual({ items: [
      { hazardId: 'h1', fromAi: true }, { permitTypeId: 't1', fromAi: true }, { isolationPointId: 'p1', fromAi: true },
      { isolationPointId: 'new-IP-008', fromAi: true }, { isolationPointId: 'new-IP-009', fromAi: true },
    ] });
    expect(r).toEqual({ added: 5, held: true });
  });

  it('reuses the points an earlier attempt made when it is pressed again, so no point is made twice', async () => {
    const { client, posts } = fake([], 1);
    const made = new Map<number, string>();
    await expect(addSuggested(client, suggestion, ['new:0', 'new:1'], target, made, 'no site')).rejects.toThrow('Refused');
    await addSuggested(client, suggestion, ['new:0', 'new:1'], target, made, 'no site');
    expect(posts.filter((p) => p.path === '/isolation-points')).toHaveLength(2);
    expect(posts.at(-1)!.body).toEqual({ items: [{ isolationPointId: 'new-IP-001', fromAi: true }, { isolationPointId: 'new-IP-002', fromAi: true }] });
  });

  it('takes an active point already at the same place on the site instead of making a second one', async () => {
    const { client, posts } = fake([{ id: 'p5', code: 'IP-005', where: '  suction VALVE ' }]);
    await addSuggested(client, suggestion, ['new:0'], target, new Map(), 'no site');
    expect(posts.map((p) => p.path)).toEqual(['/work-orders/w1/safety-items']);
    expect(posts[0].body).toEqual({ items: [{ isolationPointId: 'p5', fromAi: true }] });
  });

  it('needs a site for a new point', async () => {
    const { client } = fake([]);
    await expect(addSuggested(client, suggestion, ['new:0'], { ...target, siteId: null }, new Map(), 'Choose a site')).rejects.toThrow('Choose a site');
  });

  it('shows new points only to people who may make them', () => {
    expect(visibleSuggestion(suggestion, true).newPoints).toHaveLength(2);
    expect(visibleSuggestion(suggestion, false).newPoints).toHaveLength(0);
    expect(visibleSuggestion(suggestion, false).points).toHaveLength(1);
  });
});
