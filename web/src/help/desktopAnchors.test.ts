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
  req: [
    'req.list.new', 'req.list.search', 'req.list.first',
    'req.form.type', 'req.form.what', 'req.form.asset', 'req.form.down', 'req.form.keep-informed', 'req.form.submit',
    'req.page.approve', 'req.page.reject', 'req.page.work-order', 'req.approve.priority', 'req.approve.save', 'req.reject.reason',
    'req.loop.list', 'req.loop.comment', 'req.loop.send',
  ],
  wo: [
    'wo.list.new', 'wo.list.search', 'wo.list.filters', 'wo.list.first', 'wo.list.select-first',
    'wo.form.template', 'wo.form.title', 'wo.form.asset', 'wo.form.type', 'wo.form.priority', 'wo.form.trade', 'wo.form.team', 'wo.form.assignees',
    'wo.form.team-members', 'wo.form.planned-start', 'wo.form.hours', 'wo.form.qualifications', 'wo.form.save',
    'wo.page.status', 'wo.page.actions', 'wo.page.edit', 'wo.page.print', 'wo.page.pick-list', 'wo.page.reopen',
    'wo.status.start', 'wo.status.hold', 'wo.status.complete', 'wo.status.close', 'wo.status.cancel',
    'wo.tab.tasks', 'wo.tab.labor', 'wo.tab.contractors', 'wo.tab.parts', 'wo.tab.costs', 'wo.tab.safety', 'wo.tab.activity', 'wo.tab.files',
    'wo.labor.add', 'wo.labor.who', 'wo.labor.hours', 'wo.labor.overtime', 'wo.labor.save',
    'wo.parts.issue', 'wo.parts.order', 'wo.costs.totals', 'wo.costs.add', 'wo.comment.text', 'wo.comment.post',
    'wo.complete.notes', 'wo.complete.cause', 'wo.complete.down', 'wo.complete.save',
    'wo.hold.reason', 'wo.hold.save', 'wo.cancel.reason', 'wo.cancel.save',
    'wo.qualifications.chips', 'wo.tools.add', 'wo.tools.list', 'wo.tools.checkout',
    'wo.tasks.add', 'wo.tasks.first', 'wo.tasks.all-ok',
    'wo.plan.part', 'wo.plan.issue', 'wo.plan.request-purchase', 'wo.plan.hours',
    'wo.contractors.add', 'wo.contractors.company', 'wo.contractors.hours', 'wo.contractors.rate', 'wo.contractors.save',
    'wo.safety.points', 'wo.safety.add-from-plan', 'wo.safety.request-permit', 'wo.safety.sign-off',
    'wo.print.page',
  ],
  wg: [
    'wg.list.search', 'wg.list.first', 'wg.page.progress', 'wg.page.assign', 'wg.page.report', 'wg.page.status', 'wg.page.due', 'wg.page.comment',
  ],
  permit: [
    'permit.request.type', 'permit.request.description', 'permit.request.holder', 'permit.request.save',
    'permit.list.board', 'permit.list.filters', 'permit.list.first',
    'permit.page.status', 'permit.page.conditions', 'permit.page.approve', 'permit.page.issue', 'permit.page.suspend', 'permit.page.close',
    'permit.page.cancel', 'permit.page.gas', 'permit.page.print',
    'permit.dialog.reason', 'permit.dialog.hand-back', 'permit.dialog.save',
    'permit.board.columns', 'permit.board.list', 'permit.print.page',
  ],
  plan: [
    'plan.board.week', 'plan.board.trade', 'plan.board.team', 'plan.board.jobs', 'plan.board.first-job', 'plan.board.first-person',
    'plan.board.group-team', 'plan.board.first-team', 'plan.board.away', 'plan.board.undo',
    'plan.availability.add', 'plan.availability.person', 'plan.availability.type', 'plan.availability.from', 'plan.availability.to', 'plan.availability.save',
    'plan.timesheet.tabs', 'plan.timesheet.me', 'plan.timesheet.add', 'plan.timesheet.hours', 'plan.timesheet.save', 'plan.timesheet.first',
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
