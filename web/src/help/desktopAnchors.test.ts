import { describe, expect, it } from 'vitest';
import { loadRealAnchors, notExactlyOnce } from '../test/realAnchors';

/**
 * Every desktop help anchor of 0.44.0 (Help 2, E29), one array per area. Each is in the source exactly once, as a literal. Help 1's own
 * anchors (`TECH_ANCHORS` in `anchors.test.ts`, and the ones it put on desktop controls such as `account.two-step.start`) are not repeated here.
 * Each anchor task adds its blocks and nothing else.
 */
export const DESKTOP_ANCHORS: Record<string, string[]> = {
  shell: ['shell.nav', 'shell.color-scheme'],
  account: [
    'account.menu.language', 'account.menu.password', 'account.menu.email', 'account.menu.devices', 'account.menu.two-step',
    'account.password.current', 'account.password.new', 'account.password.save',
    'account.devices.list', 'account.devices.sign-out-others',
    'account.two-step.new-codes', 'account.two-step.passkey',
  ],
  home: ['home.cards', 'home.report-problem', 'home.counters', 'home.counter-menu', 'home.sections'],
  dash: [
    'dash.list.new', 'dash.list.first', 'dash.form.name', 'dash.form.share', 'dash.form.save',
    'dash.page.edit', 'dash.page.email', 'dash.page.copy',
    'dash.edit.add', 'dash.edit.width', 'dash.edit.move', 'dash.edit.done',
    'dash.widget.type', 'dash.widget.save',
  ],
  loc: [
    'loc.list.new-site', 'loc.tree.actions', 'loc.menu.edit', 'loc.menu.add-child', 'loc.menu.labels', 'loc.panel.view-assets', 'loc.panel.map',
    'loc.tree.first',
    'loc.site.code', 'loc.site.name', 'loc.site.time-zone', 'loc.site.pick-map', 'loc.site.save',
    'loc.form.parent', 'loc.form.code', 'loc.form.name', 'loc.form.type', 'loc.form.pick-map', 'loc.form.my-position', 'loc.form.save',
  ],
  map: [
    'map.tabs', 'map.site', 'map.colour', 'map.canvas', 'map.list', 'map.not-on-map', 'map.select-area', 'map.give-person', 'map.give-crew', 'map.report-here',
    'map.pick.canvas', 'map.pick.save',
  ],
  asset: [
    'labels.page.print', 'labels.page.layout',
    'asset.list.new', 'asset.list.search', 'asset.list.filters', 'asset.list.down-now', 'asset.list.first', 'asset.list.select-first', 'asset.list.labels', 'asset.list.compare',
    'asset.page.edit', 'asset.page.request-work', 'asset.page.transfer', 'asset.page.actions', 'asset.menu.add-component', 'asset.page.map',
    'asset.tab.specs', 'asset.tab.components', 'asset.tab.work', 'asset.tab.downtime', 'asset.tab.parts', 'asset.tab.pm', 'asset.tab.measurements',
    'asset.tab.costs', 'asset.tab.health', 'asset.tab.safety', 'asset.tab.files', 'asset.tab.transfers', 'asset.tab.history',
    'asset.transfer.to', 'asset.transfer.reason', 'asset.transfer.children', 'asset.transfer.save',
    'asset.components.add', 'asset.work.list', 'asset.history.list',
    'asset.form.number', 'asset.form.name', 'asset.form.category', 'asset.form.location', 'asset.form.parent', 'asset.form.status', 'asset.form.criticality',
    'asset.form.position', 'asset.form.pick-map', 'asset.form.save',
    'asset.compare.table', 'asset.compare.only-differences',
    'asset.specs.fields', 'asset.specs.read', 'asset.nameplate.drop', 'asset.nameplate.send',
    'asset.measurements.add', 'asset.measurements.value', 'asset.measurements.save', 'asset.measurements.chart',
    'asset.downtime.add', 'asset.downtime.reason', 'asset.downtime.save', 'asset.downtime.running', 'asset.downtime.availability',
    'asset.costs.table', 'asset.costs.with-components',
    'asset.parts.edit', 'asset.parts.copy-from', 'asset.parts.save',
    'files.upload', 'files.list',
    'asset.health.score', 'asset.health.calculate', 'asset.health.inputs',
    'asset.safety.points', 'asset.safety.new-point', 'asset.safety.suggest',
    'list.views', 'list.save-view', 'list.bulk',
  ],
  health: ['health.list.filters', 'health.list.first', 'health.list.reasons', 'health.list.export'],
  fmea: [
    'fmea.list.search', 'fmea.list.first',
    'fmea.page.tabs', 'fmea.page.new-mode', 'fmea.page.ai-draft',
    'fmea.modes.first', 'fmea.modes.rpn',
    'fmea.mode.name', 'fmea.mode.effect', 'fmea.mode.causes', 'fmea.mode.severity', 'fmea.mode.occurrence', 'fmea.mode.detection',
    'fmea.mode.add-task', 'fmea.mode.adopt', 'fmea.mode.save',
    'fmea.draft.first', 'fmea.draft.add-ticked',
    'fmea.manuals.upload', 'fmea.manuals.first', 'fmea.manual.add', 'fmea.proposals.review',
    'fmea.adopt.template', 'fmea.adopt.every', 'fmea.adopt.start', 'fmea.adopt.save',
  ],
};

/** E38: the only anchors that may have a segment starting with `permit`, `lockout` or `safety`. */
const SAFETY_ANCHORS = [
  'permit.', 'wo.safety.', 'asset.safety.', 'wo.tab.safety', 'asset.tab.safety', 'settings.safety.',
];
const hasSafetySegment = (a: string) => a.split('.').some((s) => /^(permit|lockout|safety)/.test(s));

describe('the desktop anchors', () => {
  const { real, all, nonLiteral } = loadRealAnchors();
  const entries = Object.values(DESKTOP_ANCHORS).flat();

  it('reads the sources, not nothing', () => {
    expect(real.length).toBeGreaterThan(100);
  });

  it('has every entry in the source exactly once', () => {
    expect(notExactlyOnce(entries, all)).toEqual([]);
  });

  it('has no anchor in the source that is not one literal', () => {
    expect(nonLiteral).toEqual([]);
  });

  it('names each anchor <area>.<screen>.<control>, lower case', () => {
    expect(entries.filter((a) => !/^[a-z][a-z0-9]*(\.[a-z0-9-]+){1,4}$/.test(a))).toEqual([]);
  });

  it('leaves tech.* to Help 1 and repeats no anchor, in a block or across blocks', () => {
    expect(entries.filter((a) => a.startsWith('tech.'))).toEqual([]);
    expect(entries.filter((a, i) => entries.indexOf(a) !== i)).toEqual([]);
  });

  it('has a permit, lockout or safety segment only on the anchors of E38', () => {
    expect(entries.filter((a) => hasSafetySegment(a) && !SAFETY_ANCHORS.some((p) => a.startsWith(p)))).toEqual([]);
  });
});
