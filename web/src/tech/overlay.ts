import { SIGN_OFF_PURPOSE, type QueuedChange } from './outbox';
import type { MyTool, PartRequestMark, StockUnit, TechJob, TechPoint } from './types';
import { QUEUED_PREFIX } from './tools';
import { answered, levelOf } from '@/components/measure';

/**
 * A job as the technician sees it right now: the phone's copy from the server, with the changes still waiting in the
 * queue applied on top (so a tick or a photo shows at once, with or without signal).
 */
export function withQueued(job: TechJob, queue: QueuedChange[], opts: { canIssue?: boolean; points?: TechPoint[]; /** My name and employee id: the name a queued checkout shows, and whose hours are "mine". */ myName?: string | null; me?: string } = {}): TechJob & { pendingPhotos: number; pendingSignatures: number; stepPhotos: Record<string, number> } {
  const canIssue = opts.canIssue ?? true;
  const mine = queue.filter((c) => c.workOrderId === job.id && c.state !== 'failed').sort((a, b) => a.seq - b.seq);
  let j: TechJob = { ...job, tasks: job.tasks.map((t) => ({ ...t })), myLabor: [...job.myLabor], comments: [...job.comments],
    plannedLines: job.plannedLines?.map((l) => ({ ...l })), usedParts: job.usedParts?.map((u) => ({ ...u })), units: job.units?.map((u) => ({ ...u })), isolations: job.isolations?.map((i) => ({ ...i })),
    tools: job.tools ? { planned: job.tools.planned, out: job.tools.out.map((o) => ({ ...o })) } : undefined };
  const lineFor = (p: Record<string, unknown>) =>
    j.plannedLines?.find((l) => l.id === p.lineId) ?? j.plannedLines?.find((l) => l.partId === p.partId && (l.storeId ?? null) === (p.storeId ?? null));
  let pendingPhotos = 0;
  const stepPhotos: Record<string, number> = {};
  let pendingSignatures = 0;
  for (const c of mine) {
    const p = c.payload as Record<string, unknown>;
    switch (c.type) {
      case 'task.update': {
        const t = j.tasks.find((x) => x.id === p.taskId);
        if (!t) break;
        if (typeof p.reading === 'string') t.reading = p.reading;
        if (typeof p.remarks === 'string') t.remarks = p.remarks;
        // Typed answers (0.13.0), with the level as the server will judge it.
        const kind = t.type ?? 'Check';
        if (typeof p.answer === 'string') t.answer = p.answer as typeof t.answer;
        if (typeof p.value === 'number') {
          t.value = p.value;
          const point = opts.points?.find((x) => x.id === t.measurementPointId);
          t.level = kind === 'Number' && point ? levelOf(point, p.value) : t.level ?? null;
        }
        if (typeof p.meterId === 'string') t.meterId = p.meterId;
        if (typeof p.text === 'string') t.textValue = p.text;
        if (p.isDone === false) { t.answer = null; if (kind !== 'Meter') t.level = null; if (kind === 'Number' || kind === 'Meter') t.value = null; if (kind === 'Text') t.textValue = null; }
        if (p.isDone === true && kind === 'Check' && !t.answer) t.answer = 'Ok';
        t.isDone = kind === 'Check' && t.answer === undefined ? (typeof p.isDone === 'boolean' ? p.isDone : t.isDone)
          : answered({ type: kind, answer: t.answer, value: t.value, textValue: t.textValue });
        break;
      }
      case 'labor.add':
        // Hours I log for someone else (crew hours, 0.41.0) are theirs, not mine.
        if (typeof p.employeeId === 'string' && p.employeeId !== opts.me) break;
        j.myLabor = [{ workDate: String(p.workDate), hours: Number(p.hours), overtimeHours: Number(p.overtimeHours ?? 0), notes: (p.notes as string) ?? null }, ...j.myLabor];
        break;
      case 'comment.add':
        j.comments = [{ body: String(p.body), userName: null, createdAt: c.at }, ...j.comments];
        break;
      case 'status.change':
        j = { ...j, status: p.status as TechJob['status'], holdReason: (p.holdReason as TechJob['holdReason']) ?? null };
        // A completion's cause and remedy (0.14.0); one that leaves them out keeps what the job has, as the server does.
        if (typeof p.failureCodeId === 'string') j = { ...j, failureCodeId: p.failureCodeId };
        if (typeof p.remedyId === 'string') j = { ...j, remedyId: p.remedyId };
        break;
      case 'photo.add':
        // The sign-off of the removed locks (0.40.0) stamps every removed, unsigned lock; once sent it is no longer "waiting".
        if (p.purpose === SIGN_OFF_PURPOSE) for (const i of j.isolations ?? []) if (i.removedAt && !i.signedOffAt) i.signedOffAt = c.at;
        if ('sentAt' in c) break;
        if ((p as { kind?: string }).kind === 'signature') pendingSignatures++; else pendingPhotos++;
        if (typeof p.taskId === 'string') stepPhotos[p.taskId] = (stepPhotos[p.taskId] ?? 0) + 1;
        break;
      // Parts (0.11.0): until the next copy the line shows them used (or, for people who may not issue stock, asked for).
      case 'part.use':
      case 'stock.issue': {
        const qty = Number(p.quantity) || 0;
        const line = lineFor(p);
        if (c.type === 'part.use' && !canIssue) {
          if (line) line.quantity = Math.max(line.quantity, line.issued + qty);
          else j.plannedLines = [...(j.plannedLines ?? []), { id: `queued-${c.clientId}`, partId: String(p.partId), storeId: (p.storeId as string) ?? null, quantity: qty, issued: 0 }];
        } else if (line) line.issued += qty;
        else {
          const used = j.usedParts?.find((u) => u.partId === p.partId && u.storeId === p.storeId);
          if (used) used.issued += qty;
          else j.usedParts = [...(j.usedParts ?? []), { partId: String(p.partId), storeId: String(p.storeId), issued: qty }];
        }
        break;
      }
      case 'part.return': {
        let qty = Number(p.quantity) || 0;
        const line = lineFor(p);
        if (line && line.issued > 0) { const back = Math.min(qty, line.issued); line.issued -= back; qty -= back; }
        const used = j.usedParts?.find((u) => u.partId === p.partId && u.storeId === p.storeId);
        if (used && qty > 0) used.issued -= qty;
        j.usedParts = j.usedParts?.filter((u) => u.issued > 0);
        break;
      }
      // Part requests (0.34.0): the request adds to the job's line for the part (whatever its store) or makes one; a cancel takes it off again, never below what was issued.
      case 'part.request': {
        const qty = Number(p.quantity) || 0;
        const request: PartRequestMark = { id: `queued-${c.clientId}`, quantity: qty, status: 'Open', state: 'requested', mine: true };
        const line = j.plannedLines?.find((l) => l.partId === p.partId);
        // B14: the larger of what was planned and what was already issued, plus what was asked.
        if (line) { line.quantity = Math.max(line.quantity, line.issued) + qty; line.requests = [...(line.requests ?? []), request]; }
        else j.plannedLines = [...(j.plannedLines ?? []), { id: `queued-${c.clientId}`, partId: String(p.partId), storeId: (p.storeId as string) ?? j.defaultStoreId ?? null, quantity: qty, issued: 0, requests: [request] }];
        break;
      }
      case 'part.request.cancel': {
        const line = j.plannedLines?.find((l) => l.requests?.some((r) => r.id === p.requestId));
        const request = line?.requests?.find((r) => r.id === p.requestId);
        if (line && request) { line.quantity = Math.max(line.issued, line.quantity - request.quantity); line.requests = line.requests!.filter((r) => r !== request); }
        break;
      }
      // Serial units (0.24.0): a fit shows the unit on the job at once (the change carries its serial and part for this), a removal takes it off.
      case 'unit.fit':
        j.units = [...(j.units ?? []).filter((u) => u.id !== p.unitId), { id: String(p.unitId), assetNumber: String(p.assetNumber ?? ''), serialNumber: (p.serialNumber as string) ?? null,
          partId: String(p.partId ?? ''), partName: (p.partName as string) ?? null, fittedToId: String(p.assetId) }];
        break;
      case 'unit.remove':
        j.units = (j.units ?? []).filter((u) => u.id !== p.unitId);
        break;
      // Tools (0.41.0): a checkout shows the unit out on the job at once, a return takes it off. A unit already out is not added again (a copy fetched
      // after the send has it), and a refused change is not in this list, so the job shows what the server holds.
      case 'tool.checkout': {
        const out = j.tools?.out ?? [];
        if (typeof p.unitId !== 'string' || out.some((o) => o.unitId === p.unitId)) break;
        j.tools = { planned: j.tools?.planned ?? [], out: [...out, { checkoutId: `${QUEUED_PREFIX}${c.clientId}`, unitId: p.unitId, unitNumber: String(p.unitNumber ?? ''),
          partName: String(p.partName ?? ''), employeeName: opts.myName ?? null, outAt: c.at, dueBackAt: (p.dueBackAt as string) ?? null }] };
        break;
      }
      case 'tool.return':
        if (j.tools) j.tools = { planned: j.tools.planned, out: j.tools.out.filter((o) => o.unitId !== p.unitId && o.checkoutId !== p.checkoutId) };
        break;
      // Locks (0.40.0), at the time they were pressed; a change the server will refuse (out of order, already on) shows nothing, as it will do nothing.
      case 'lockout.apply': {
        const i = j.isolations?.find((x) => x.id === p.isolationId);
        if (!i || (i.appliedAt && !i.removedAt)) break;
        Object.assign(i, { lockNumber: String(p.lockNumber ?? ''), appliedAt: c.at, verifiedAt: null, removedAt: null, signedOffAt: null });
        break;
      }
      case 'lockout.verify': {
        const i = j.isolations?.find((x) => x.id === p.isolationId);
        if (i?.appliedAt && !i.removedAt && !i.verifiedAt && Date.parse(c.at) >= Date.parse(i.appliedAt)) i.verifiedAt = c.at;
        break;
      }
      case 'lockout.remove': {
        const i = j.isolations?.find((x) => x.id === p.isolationId);
        if (i?.appliedAt && !i.removedAt && Date.parse(c.at) >= Date.parse(i.appliedAt)) i.removedAt = c.at;
        break;
      }
    }
  }
  return { ...j, pendingPhotos, pendingSignatures, stepPhotos };
}

/** A change the server took, with when: the view keeps showing it until a copy of the jobs fetched after that arrives. */
export type SentChange = QueuedChange & { sentAt: number };

/**
 * The sent changes still to show on top of the phone's copy: those sent after the copy was fetched (`fetchedAt`, the
 * time the fetch started). A sent photo isn't shown as waiting; it appears with the job's files on the next copy. A sent lock sign-off stays, so the
 * stamped locks don't show as unsigned until the next copy.
 */
export function stillShown(sent: SentChange[], fetchedAt: number | undefined): SentChange[] {
  return sent.filter((c) => (c.type !== 'photo.add' || (c.payload as { purpose?: string } | null)?.purpose === SIGN_OFF_PURPOSE) && (fetchedAt === undefined || c.sentAt > fetchedAt));
}

/** The name a queued checkout shows as its holder: my name, or the translated "Me" the caller passes when my profile has none. */
export const queuedHolder = (fullName: string | null | undefined, me: string): string => fullName?.trim() || me;

/**
 * The units in store as the technician sees them right now (0.24.0): a queued fit takes the unit out; a queued removal back to a
 * store puts it in the job's default store (where the server will return it). A queued tool checkout shows the tool out to me (`myName`, which the
 * screens build with {@link queuedHolder} so it is never blank), a queued return puts it back in the crib (0.41.0).
 */
export function unitsWithQueued(units: StockUnit[], queue: QueuedChange[], jobs: TechJob[], myName?: string | null): StockUnit[] {
  let list = units.map((u) => ({ ...u }));
  const fittedNow = new Map<string, StockUnit>();
  for (const c of queue.filter((x) => x.state !== 'failed').sort((a, b) => a.seq - b.seq)) {
    const p = c.payload as Record<string, unknown>;
    if (c.type === 'unit.fit') {
      const was = list.find((u) => u.id === p.unitId);
      if (was) fittedNow.set(was.id, was);
      list = list.filter((u) => u.id !== p.unitId);
    } else if (c.type === 'tool.checkout' || c.type === 'tool.return') {
      const u = list.find((x) => x.id === p.unitId);
      if (!u) continue;
      if (c.type === 'tool.return') u.outTo = null;
      else if (!u.outTo) u.outTo = myName?.trim() || '—';
    } else if (c.type === 'unit.remove' && p.outcome === 'Store') {
      const job = jobs.find((x) => x.id === c.workOrderId);
      const onJob = job?.units?.find((u) => u.id === p.unitId);
      const known = onJob ? { id: onJob.id, assetNumber: onJob.assetNumber, serialNumber: onJob.serialNumber, partId: onJob.partId } : fittedNow.get(String(p.unitId));
      if (known && job?.defaultStoreId && !list.some((u) => u.id === known.id))
        list.push({ id: known.id, assetNumber: known.assetNumber, serialNumber: known.serialNumber, partId: known.partId, storeId: job.defaultStoreId });
    }
  }
  return list;
}

/**
 * The tools out to me as I see them right now (0.41.0): the copy's list with my queued checkouts added and my queued returns taken off. `me` is my user id: only
 * my own changes count. A refused change is not here, so the list is what the server holds; a unit the copy already has is never listed twice.
 */
export function myToolsWithQueued(tools: MyTool[], queue: QueuedChange[], jobs: TechJob[], me: string): MyTool[] {
  let list = tools.map((t) => ({ ...t }));
  for (const c of queue.filter((x) => x.state !== 'failed' && x.userId === me).sort((a, b) => a.seq - b.seq)) {
    const p = c.payload as Record<string, unknown>;
    if (c.type === 'tool.checkout') {
      if (typeof p.unitId !== 'string' || list.some((t) => t.unitId === p.unitId)) continue;
      const jobId = (p.workOrderId as string | undefined) ?? c.workOrderId ?? null;
      list.push({ checkoutId: `${QUEUED_PREFIX}${c.clientId}`, unitId: p.unitId, unitNumber: String(p.unitNumber ?? ''), partName: String(p.partName ?? ''), workOrderId: jobId,
        workOrderNumber: jobs.find((j) => j.id === jobId)?.number ?? null, outAt: c.at, dueBackAt: (p.dueBackAt as string) ?? null, overdue: false });
    } else if (c.type === 'tool.return') list = list.filter((t) => t.unitId !== p.unitId && t.checkoutId !== p.checkoutId);
  }
  return list;
}
