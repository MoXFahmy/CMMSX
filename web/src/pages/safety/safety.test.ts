import { createElement } from 'react';
import { describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import { renderSeeded } from '@/test/render';
import { ENERGY_TYPES, LOCK_TYPES, PERMIT_ANSWERS, PERMIT_SIGNATURE_ROLES, PERMIT_STATUSES, VERIFY_METHODS, type PlanItem, type SafetySuggestion } from '@/api/types';
import { addedByLine, enumLabel, gasLimitLabel, nextPointCodes, planOf, precautionLines, startUnticked } from './safety';
import { PlanPanel } from './PlanPanel';
import { SuggestChoices, suggestionRows } from './SuggestDialog';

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
