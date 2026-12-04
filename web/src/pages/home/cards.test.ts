import { describe, expect, it } from 'vitest';
import { canUseCard, CARD_INFO, CLASSIC_LAYOUT, gridRows, HOME_CARD_TYPES, homeChoice, type HomeCard, type HomeCardType } from './cards';

const c = (type: HomeCardType, tiles?: HomeCard['tiles']): HomeCard => ({ type, tiles });
const only = (...perms: string[]) => (p: string) => perms.includes(p);
const types = (rows: HomeCard[][]) => rows.map((r) => r.map((x) => x.type));

describe('home cards', () => {
  it('pairs half cards and keeps full cards alone', () => {
    expect(types(gridRows([c('my-work'), c('late-work'), c('assets-down'), c('work-summary'), c('low-stock')])))
      .toEqual([['my-work', 'late-work'], ['assets-down'], ['work-summary'], ['low-stock']]);
    expect(types(gridRows([]))).toEqual([]);
  });

  it('checks what each card needs', () => {
    expect(canUseCard(c('work-summary'), only('dashboard.view'), {})).toBe(false);
    expect(canUseCard(c('work-summary'), only('dashboard.view', 'workorders.view'), {})).toBe(true);
    expect(canUseCard(c('my-approvals'), only('purchasing.approve'), {})).toBe(true);
    expect(canUseCard(c('my-approvals'), only('purchasing.approveRequests'), {})).toBe(true);
    expect(canUseCard(c('my-approvals'), only('inventory.approveLevels'), {})).toBe(true);
    expect(canUseCard(c('my-approvals'), only('purchasing.view'), {})).toBe(false);
    expect(canUseCard(c('my-work'), only('workorders.view'), { employeeId: null })).toBe(false);
    expect(canUseCard(c('my-work'), only('workorders.view'), { employeeId: 'e1' })).toBe(true);
    expect(canUseCard(c('shortcuts', []), only(), {})).toBe(false);
    expect(canUseCard(c('shortcuts', [{ label: 'Go', color: 'blue', to: '/assets' }]), only(), {})).toBe(true);
  });

  it('homeChoice falls back when no card is usable', () => {
    const cards = [c('my-work'), c('low-stock')];
    expect(homeChoice(cards, only('requests.create', 'dashboard.view'), {})).toEqual({ kind: 'classic' });
    expect(homeChoice(cards, only('requests.create'), {})).toEqual({ kind: 'empty' });
    expect(homeChoice([], only('dashboard.view'), {})).toEqual({ kind: 'classic' });
    expect(homeChoice(cards, only('inventory.view', 'workorders.view'), { employeeId: 'e1' })).toEqual({ kind: 'role', cards });
    expect(homeChoice([c('low-stock'), c('my-work'), c('late-work')], only('workorders.view'), {})).toEqual({ kind: 'role', cards: [c('late-work')] });
  });

  it('the bulletin card needs nothing, is half width, and comes just before the shortcuts', () => {
    expect(canUseCard(c('bulletin'), only(), {})).toBe(true);
    expect(CARD_INFO.bulletin).toEqual({ width: 'half', group: 'tools', needs: [] });
    expect(HOME_CARD_TYPES.at(-2)).toBe('bulletin');
    expect(HOME_CARD_TYPES.at(-1)).toBe('shortcuts');
    expect(types(gridRows([c('bulletin'), c('my-work'), c('shortcuts', [{ label: 'Go', color: 'blue', to: '/assets' }])]))).toEqual([['bulletin', 'my-work'], ['shortcuts']]);
    expect(homeChoice([c('bulletin')], only(), {})).toEqual({ kind: 'role', cards: [c('bulletin')] });
  });

  it('the dashboard card needs dashboard.view, is full width, and carries the dashboard it shows', () => {
    expect(canUseCard({ type: 'dashboard', dashboardId: 'd1' }, only('dashboard.view'), {})).toBe(true);
    expect(canUseCard({ type: 'dashboard', dashboardId: 'd1' }, only(), {})).toBe(false);
    expect(CARD_INFO.dashboard.width).toBe('full');
    expect(HOME_CARD_TYPES.slice(-3)).toEqual(['dashboard', 'bulletin', 'shortcuts']);
    expect(types(gridRows([c('my-work'), { type: 'dashboard', dashboardId: 'd1' }, c('late-work')]))).toEqual([['my-work'], ['dashboard'], ['late-work']]);
  });

  it("the classic layout is today's dashboard in order", () => {
    expect(CLASSIC_LAYOUT).toEqual(['work-summary', 'work-by-site', 'urgent-work', 'asset-summary', 'assets-by-status', 'assets-by-category',
      'assets-by-site', 'warranty-soon', 'recent-assets']);
  });
});
