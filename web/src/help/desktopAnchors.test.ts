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
    'dash.widget.type', 'dash.widget.save', 'dash.widget.kpi-trend',
  ],
  loc: [
    'loc.list.new-site', 'loc.tree.actions', 'loc.menu.edit', 'loc.menu.add-child', 'loc.menu.labels', 'loc.panel.view-assets', 'loc.panel.map',
    'loc.tree.first',
    'loc.site.code', 'loc.site.name', 'loc.site.time-zone', 'loc.site.pick-map', 'loc.site.save',
    'loc.form.parent', 'loc.form.code', 'loc.form.name', 'loc.form.type', 'loc.form.pick-map', 'loc.form.my-position', 'loc.form.save',
  ],
  map: [
    'map.tabs', 'map.site', 'map.colour', 'map.canvas', 'map.list', 'map.not-on-map', 'map.select-area', 'map.give-person', 'map.give-crew', 'map.report-here',
    'map.pick.canvas', 'map.pick.save', 'map.area', 'map.give-who',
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
    'asset.transfer.location', 'asset.list.select-all', 'asset.nameplate.review', 'asset.safety.suggestions',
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
    'wo.tab.tasks', 'wo.tab.labor', 'wo.tab.contractors', 'wo.tab.parts', 'wo.tab.costs', 'wo.tab.safety', 'wo.tab.activity', 'wo.tab.files', 'wo.tab.tools',
    'wo.labor.add', 'wo.labor.who', 'wo.labor.hours', 'wo.labor.overtime', 'wo.labor.save',
    'wo.parts.issue', 'wo.parts.order', 'wo.costs.totals', 'wo.costs.add', 'wo.comment.text', 'wo.comment.post',
    'wo.complete.notes', 'wo.complete.cause', 'wo.complete.down', 'wo.complete.hours', 'wo.complete.save',
    'wo.hold.reason', 'wo.hold.save', 'wo.cancel.reason', 'wo.cancel.save',
    'wo.qualifications.chips', 'wo.tools.add', 'wo.tools.list', 'wo.tools.checkout', 'wo.tools.tool', 'wo.tools.hours', 'wo.tools.save',
    'wo.tasks.add', 'wo.tasks.create', 'wo.tasks.first', 'wo.tasks.all-ok',
    'wo.plan.part', 'wo.plan.part-pick', 'wo.plan.quantity', 'wo.plan.save', 'wo.plan.issue', 'wo.plan.request-purchase', 'wo.plan.hours',
    'wo.contractors.add', 'wo.contractors.company', 'wo.contractors.hours', 'wo.contractors.rate', 'wo.contractors.done', 'wo.contractors.save',
    'wo.safety.points', 'wo.safety.add-from-plan', 'wo.safety.request-permit', 'wo.safety.sign-off', 'wo.safety.permits',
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
    'permit.dialog.reason', 'permit.dialog.hand-back', 'permit.dialog.save', 'permit.dialog.questions',
    'permit.board.columns', 'permit.board.list', 'permit.print.page',
  ],
  plan: [
    'plan.board.week', 'plan.board.trade', 'plan.board.team', 'plan.board.jobs', 'plan.board.first-job', 'plan.board.first-person',
    'plan.board.group-team', 'plan.board.first-team', 'plan.board.away', 'plan.board.undo',
    'plan.availability.add', 'plan.availability.person', 'plan.availability.type', 'plan.availability.from', 'plan.availability.to', 'plan.availability.save',
    'plan.availability.employee',
    'plan.timesheet.tabs', 'plan.timesheet.me', 'plan.timesheet.add', 'plan.timesheet.hours', 'plan.timesheet.save', 'plan.timesheet.first',
  ],
  pm: [
    'pm.tabs', 'pm.schedules.new', 'pm.schedules.search', 'pm.schedules.first', 'pm.schedules.pause', 'pm.tasks.new', 'pm.tasks.first',
    'pm.generate.until', 'pm.generate.list', 'pm.generate.create', 'pm.generate.now', 'pm.forecast.range', 'pm.forecast.chart',
    'pm.meters.new', 'pm.meters.first', 'pm.meters.log', 'pm.meters.reading', 'pm.meters.confirm',
    'pm.form.code', 'pm.form.name', 'pm.form.template', 'pm.form.assets', 'pm.form.site', 'pm.form.asset', 'pm.form.group', 'pm.form.multi-mode',
    'pm.form.type-meter', 'pm.form.time-based', 'pm.form.every', 'pm.form.unit', 'pm.form.basis', 'pm.form.meter', 'pm.form.meter-interval',
    'pm.form.next-reading', 'pm.form.start', 'pm.form.calendar', 'pm.form.lead-days', 'pm.form.occurrences', 'pm.form.save',
    'pm.template.code', 'pm.template.name', 'pm.template.title', 'pm.template.trade', 'pm.template.hours', 'pm.template.parts', 'pm.template.tools',
    'pm.template.save', 'pm.template.new-wo', 'pm.template.steps', 'pm.template.new-step', 'pm.template.add-step',
    'pm.calendars.new', 'pm.calendars.code', 'pm.calendars.name', 'pm.calendars.dates', 'pm.calendars.every', 'pm.calendars.first-date', 'pm.calendars.save',
    'pm.calendars.first',
    'pm.points.new', 'pm.points.code', 'pm.points.name', 'pm.points.kind', 'pm.points.limits', 'pm.points.valid-min', 'pm.points.valid-max', 'pm.points.save',
    'pm.points.first',
    'pm.review.first', 'pm.review.show', 'pm.review.apply',
  ],
  inv: [
    'inv.tabs', 'inv.parts.new', 'inv.parts.search', 'inv.parts.filters', 'inv.parts.first', 'inv.parts.below-reorder',
    'inv.page.stock-movement', 'inv.page.receive', 'inv.movement.issue', 'inv.movement.return', 'inv.movement.transfer', 'inv.movement.adjust',
    'inv.abc.recalculate', 'inv.stores.new', 'inv.stores.first', 'inv.store.code', 'inv.store.name', 'inv.store.staging', 'inv.store.save',
    'inv.transactions.first', 'inv.tools.link',
    'inv.tx.part', 'inv.tx.store', 'inv.tx.qty', 'inv.tx.work-order', 'inv.tx.save',
    'inv.part.number', 'inv.part.description', 'inv.part.group', 'inv.part.unit', 'inv.part.store', 'inv.part.bin', 'inv.part.price', 'inv.part.supplier',
    'inv.part.critical', 'inv.part.serial', 'inv.part.tool', 'inv.part.save', 'inv.part.add-store', 'inv.part.min', 'inv.part.reorder', 'inv.part.max',
    'inv.part-page.edit', 'inv.part-page.issue', 'inv.part-page.receive', 'inv.part-page.abc', 'inv.part-page.tab-levels', 'inv.part-page.tab-units',
    'inv.part-page.tab-kits', 'inv.part-page.tab-transactions', 'inv.part-page.levels', 'inv.part-page.actions',
    'inv.levels.table', 'inv.levels.first', 'inv.levels.recalculate', 'inv.levels.explain', 'inv.levels.propose',
    'inv.counts.new', 'inv.counts.store', 'inv.counts.name', 'inv.counts.open', 'inv.counts.first', 'inv.counts.qty', 'inv.counts.post',
    'inv.shortages.list', 'inv.shortages.first', 'inv.stock-take.start', 'inv.stock-take.post',
    'inv.cycle.list', 'inv.cycle.today', 'inv.cycle.continue',
    'inv.pick.store', 'inv.pick.day', 'inv.pick.first', 'inv.pick.stage', 'inv.pick.ready-all', 'inv.pick.print',
    'inv.transfers.new', 'inv.transfers.first', 'inv.ship.from', 'inv.ship.to', 'inv.ship.qty', 'inv.ship.send', 'inv.ship.receive', 'inv.ship.part',
    'inv.units.search', 'inv.units.first', 'inv.units.ending', 'inv.part-units.add', 'inv.part-units.first', 'inv.part-units.actions', 'inv.part-units.repair',
    'inv.kits.make', 'inv.kits.per-kit', 'inv.kits.save', 'inv.kits.assemble', 'inv.kits.how-many', 'inv.kits.add-part', 'inv.kits.part',
    'inv.changes.first', 'inv.change.details', 'inv.change.approve', 'inv.change.reject', 'inv.change.withdraw',
    'inv.tools.first', 'inv.tools.checkout', 'inv.tools.return', 'inv.tools.lost', 'inv.tools.overdue', 'inv.tools.to', 'inv.tools.due', 'inv.tools.save',
  ],
  pur: [
    'pur.tabs', 'pur.new-request', 'pur.new-order', 'pur.orders.search', 'pur.orders.first', 'pur.proposal.first', 'pur.proposal.qty', 'pur.proposal.order', 'pur.proposal.tick',
    'pur.requests.first', 'pur.requests.waiting',
    'pur.request.site', 'pur.request.needed-by', 'pur.request.add-line', 'pur.request.line-part', 'pur.request.line-qty', 'pur.request.save',
    'pur.request.submit', 'pur.request.approve', 'pur.request.order', 'pur.request.comment', 'pur.approval.steps',
    'pur.from-requests.supplier', 'pur.from-requests.save',
    'pur.order.supplier', 'pur.order.expected', 'pur.order.add-line', 'pur.order.line-part', 'pur.order.line-qty', 'pur.order.line-price', 'pur.order.save',
    'pur.order.submit', 'pur.order.approve', 'pur.order.send', 'pur.order.print', 'pur.order.receive', 'pur.order.actions',
    'pur.receive.date', 'pur.receive.note', 'pur.receive.qty', 'pur.receive.post',
    'pur.companies.new', 'pur.companies.first', 'pur.company.name', 'pur.company.roles', 'pur.company.catalogue', 'pur.company.save',
    'pur.order.site', 'pur.send.to', 'pur.send.go', 'pur.print.page', 'pur.companies.search', 'pur.company.code', 'pur.company.email',
  ],
  appr: ['appr.list.first', 'appr.list.approve'],
  con: [
    'con.list.new', 'con.list.attention', 'con.list.first',
    'con.form.title', 'con.form.company', 'con.form.type', 'con.form.start', 'con.form.end', 'con.form.value', 'con.form.auto-renew', 'con.form.notice',
    'con.form.alert', 'con.form.save',
    'con.page.dates', 'con.page.amend', 'con.page.terminate',
  ],
  rep: [
    'rep.list.find', 'rep.list.first', 'rep.list.kpis', 'rep.list.schedules', 'rep.run.period', 'rep.run.filters', 'rep.run.table', 'rep.run.export',
    'rep.run.print', 'rep.run.schedule', 'rep.run.save',
    'rep.schedule.day', 'rep.schedule.hour', 'rep.schedule.recipients', 'rep.schedule.save',
    'rep.schedules.first', 'rep.schedules.send-now',
    'rep.kpis.choose', 'rep.kpis.period', 'rep.kpis.chart',
    'rep.budgets.year', 'rep.budgets.grid', 'rep.budgets.actual', 'rep.budgets.cost-centres', 'rep.budgets.save',
  ],
  ppl: [
    'ppl.tab.people', 'ppl.tab.teams', 'ppl.tab.trades', 'ppl.tab.qualifications', 'ppl.tab.crew-types',
    'people.list.new', 'ppl.list.search', 'ppl.list.first', 'ppl.form.code', 'ppl.form.name', 'ppl.form.trades', 'ppl.form.sites', 'ppl.form.rate', 'people.form.login', 'ppl.form.save',
    'ppl.teams.new', 'ppl.team.code', 'ppl.team.name', 'ppl.team.members', 'ppl.team.lead', 'ppl.team.crew-type', 'ppl.team.save',
    'ppl.qualifications.new', 'ppl.qualifications.first', 'ppl.qualification.save',
    'ppl.crew-types.new', 'ppl.crew-type.save',
    'ppl.qualification.code', 'ppl.qualification.name', 'ppl.qualification.validity', 'ppl.crew-type.code', 'ppl.crew-type.name',
    'ppl.person-qualifications.open', 'ppl.person-qualifications.add', 'ppl.person-qualifications.type', 'ppl.person-qualifications.issued',
    'ppl.person-qualifications.until', 'ppl.person-qualifications.save',
  ],
  settings: [
    'settings.tabs', 'settings.org.name', 'settings.org.currency', 'settings.org.time-zone', 'settings.org.language', 'settings.org.numbering', 'settings.org.save',
    'settings.categories.new', 'settings.categories.first', 'settings.categories.code', 'settings.categories.name', 'settings.categories.save',
    'settings.fields.new', 'settings.fields.label', 'settings.fields.save',
    'settings.users.invite', 'settings.users.first', 'settings.users.name', 'settings.users.email', 'settings.users.role', 'settings.users.sites', 'settings.users.save',
    'settings.maps.on', 'settings.devices.list', 'settings.devices.sign-out',
    'settings.lookup.new', 'settings.lookup.first', 'settings.lookup.code', 'settings.lookup.name', 'settings.lookup.save',
    'settings.causes.new', 'settings.causes.save',
    'settings.request-types.new', 'settings.request-types.code', 'settings.request-types.name', 'settings.request-types.auto-approve', 'settings.request-types.save',
    'settings.lists.first', 'settings.lists.save',
    'settings.brands.new', 'settings.brands.name', 'settings.brands.save', 'settings.asset-groups.new', 'settings.asset-groups.code', 'settings.asset-groups.name',
    'settings.asset-groups.members', 'settings.asset-groups.save',
    'settings.units.new', 'settings.units.symbol', 'settings.units.name', 'settings.units.name-ar', 'settings.units.save', 'settings.inventory.cycle', 'settings.inventory.save',
    'settings.notifications.grid', 'settings.notifications.test', 'settings.notifications.save',
    'settings.bulletin.new', 'settings.bulletin.title', 'settings.bulletin.body', 'settings.bulletin.roles', 'settings.bulletin.save',
    'settings.cost-centres.new', 'settings.cost-centres.code', 'settings.cost-centres.name', 'settings.cost-centres.parent', 'settings.cost-centres.save',
    'settings.purchasing.new-level', 'settings.purchasing.amount', 'settings.purchasing.approver', 'settings.purchasing.try', 'settings.purchasing.save',
    'settings.contractor-categories.new', 'settings.contractor-categories.save', 'settings.contracts.save',
    'settings.purchasing.name', 'settings.contractor-categories.code', 'settings.contractor-categories.name',
    'settings.roles.new', 'settings.roles.first', 'settings.roles.name', 'settings.roles.wo-view', 'settings.roles.wo-edit',
    'settings.roles.tabs', 'settings.roles.permissions', 'settings.roles.save', 'settings.roles.home',
    'settings.api-keys.new', 'settings.api-keys.name', 'settings.api-keys.read-only', 'settings.api-keys.expires', 'settings.api-keys.make',
    'settings.security.tabs', 'settings.security.overview', 'settings.security.password', 'settings.security.two-step', 'settings.security.sessions', 'settings.security.save',
    'settings.activity.search', 'settings.activity.filters', 'settings.activity.first', 'settings.activity.export',
    'settings.reviews.first', 'settings.review.list', 'settings.review.keep',
    'settings.storage.usage', 'settings.your-data.prepare', 'settings.your-data.monthly',
    'settings.print.first', 'settings.print.editor', 'settings.print.save',
    'settings.import.kind', 'settings.import.template', 'settings.import.file', 'settings.import.check', 'settings.import.run',
    'settings.ai.limits', 'settings.ai.list', 'settings.ai.export',
    'settings.health.matrix', 'settings.health.save', 'settings.stock.service', 'settings.stock.save',
    'settings.safety.tabs', 'settings.safety.tab-types', 'settings.safety.tab-hazards', 'settings.safety.tab-points',
    'settings.safety.type-new', 'settings.safety.type-save', 'settings.safety.hazard-new', 'settings.safety.hazard-save',
    'settings.safety.point-new', 'settings.safety.point-energy', 'settings.safety.point-save',
    'settings.print.papers', 'settings.print.copy', 'settings.print.default', 'settings.print.logo', 'settings.print.blocks', 'settings.print.preview',
    'settings.health.weights',
    'settings.safety.hazard-code', 'settings.safety.hazard-name', 'settings.safety.point-site', 'settings.safety.point-code', 'settings.safety.point-where',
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
