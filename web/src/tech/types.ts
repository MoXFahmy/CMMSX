import type { HoldReason, WorkOrderStatus, WorkPriority, WorkType } from '@/api/types';
import type { HistoryRow } from '@/components/codeSuggest';

/** A job as the phone keeps it (GET /api/tech/bundle). */
/** A job's checklist step; 0.13.0 adds its type, answer, level and follow-up (optional: a copy from an older server has none). */
export type TechStep = { id: string; sequence: number; description: string; isDone: boolean; reading?: string | null; remarks?: string | null; assetId?: string | null;
  updatedAt?: string | null; updatedByName?: string | null; type?: import('@/components/measure').StepType; unit?: string | null; decimals?: number | null;
  measurementPointId?: string | null; meterId?: string | null; photoRequired?: boolean; beforeStart?: boolean; answer?: import('@/components/measure').StepAnswer | null;
  value?: number | null; textValue?: string | null; level?: import('@/components/measure').MeasureLevel | null; followUpNumber?: string | null };
/** A permit of a job as the phone shows it, read-only (0.40.0); `typeName` is in the phone's language. */
export type TechPermit = { id: string; number: string; permitTypeId: string; typeName?: string | null; status: 'Requested' | 'Approved' | 'Issued' | 'Suspended' | 'Closed' | 'Cancelled';
  issuedAt?: string | null; validTo?: string | null; holderName?: string | null };
/** A lock of a job (0.40.0): an isolation point and the cycle of its lock; `sharedWith` names the other live permits relying on the same point. */
export type TechIsolation = { id: string; code: string; where: string; energyType?: string | null; lockType?: string | null; verifyMethod?: string | null; lockNumber?: string | null;
  appliedAt?: string | null; appliedByName?: string | null; verifiedAt?: string | null; removedAt?: string | null; signedOffAt?: string | null; sharedWith?: string[] };
export type TechPoint = import('@/components/measure').PointLimits & { id: string; code?: string; name?: string };

export type TechJob = {
  id: string; number: string; title: string; description?: string | null; type: WorkType; priority: WorkPriority; status: WorkOrderStatus;
  holdReason?: HoldReason | null; dueDate?: string | null; dueAt?: string | null; plannedStart?: string | null; siteId: string;
  /** The team the job was given to (0.9.0): it's on this phone because the person is in that team. */
  teamName?: string | null;
  /** 0.10.0: when the work may be done, and "only while the asset is stopped". */
  accessWindows?: { start: string; end: string; note?: string | null }[]; onlyWhenStopped?: boolean;
  /** What was seen, what was wrong, what was done (0.14.0). */
  symptomId?: string | null; failureCodeId?: string | null; remedyId?: string | null;
  /** 0.31.0: where the job's code history is kept in the bundle (its asset, model and category); missing from older servers. */
  historyKey?: { assetId: string | null; modelKey: string | null; categoryId: string | null } | null;
  /** downSince: when the asset's open stop began (as of the last refresh); empty while it runs. */
  asset?: { id: string; assetNumber: string; name: string; notesToTechnician?: string | null; downSince?: string | null } | null;
  /** The job's own stop on the asset's downtime log (as of the last refresh): completing the job ends it and fills the downtime. */
  downtime?: { startedAt: string; endedAt?: string | null } | null;
  location?: { id: string; path?: string | null; notesToTechnician?: string | null } | null;
  /** 0.28.0: the template's safety notes, in the phone's language. */
  safetyNotes?: string | null;
  roundAssets: { id: string; assetNumber: string; name: string }[];
  tasks: TechStep[];
  plannedParts: { partNumber: string; partName: string; unitOfMeasure: string; quantity: number; storeCode?: string | null }[];
  /** `safetyRecord`: "lock-sign-off" or "permit-signature" for a picture that is part of a safety record (0.40.0), else null. */
  files: { id: string; fileName: string; contentType: string; isSignature: boolean; signedBy?: string | null; workOrderTaskId?: string | null; safetyRecord?: string | null }[];
  /** 0.12.0: the work template's documents, opened online (not kept on the phone). */
  templateDocuments?: { id: string; fileName: string; contentType: string }[];
  comments: { body: string; userName?: string | null; createdAt: string }[];
  /** 0.12.0: the group the job belongs to, with the comments its work orders share (read-only on the phone). */
  group?: { number: string; comments: { body: string; userName?: string | null; createdAt: string }[] } | null;
  myLabor: { workDate: string; hours: number; overtimeHours: number; notes?: string | null }[];
  /** Anyone has logged hours on the job (copies saved before 0.5.5 don't say). */
  hasLabor?: boolean;
  /** 0.11.0: planned lines (to mark used) and the job site's default store. */
  plannedLines?: PlannedLine[]; defaultStoreId?: string | null;
  /** Parts issued to the job with no planned line for that part and store (to give back). */
  usedParts?: UsedPart[];
  /** The people on the job and its team's members (a crew leader logs their hours). */
  crew?: { employeeId: string; name: string }[];
  /** 0.24.0: serial units fitted to the job's asset(s). */
  units?: TechUnit[];
  /** 0.34.0: when the store keeper marked the job's parts ready (Mark ready); empty before that. */
  partsReady?: string | null;
  /** 0.40.0: the job's permits, the permit types it requires and its locks; missing from older servers. */
  permits?: TechPermit[]; requiredPermitTypes?: { id: string; name: string }[]; isolations?: TechIsolation[];
  /** 0.41.0: the tools planned for the job and those out on it now; missing from older servers. */
  tools?: TechJobTools;
  /** 0.41.0: who leads the job's team (the lead logs the crew's hours, even without the log-for-others right). */
  crewLeadId?: string | null;
};

/** A tool line planned on a job (0.41.0): `storeId` is where its units come from; null means any store. */
export type PlannedTool = { partId: string; partName: string; quantity: number; plannedHours?: number | null; storeId?: string | null };
/** A tool out on a job (0.41.0). `checkoutId` starts with `queued-` for a checkout still waiting on the phone; `dueBackAt` is empty for that one until it syncs. */
export type JobToolOut = { checkoutId: string; unitId: string; unitNumber: string; partName: string; employeeName?: string | null; outAt: string; dueBackAt?: string | null };
export type TechJobTools = { planned: PlannedTool[]; out: JobToolOut[] };

/** A tool out to me (0.41.0): `workOrderId` is empty for a checkout to a person alone, which is returned without hours. */
export type MyTool = { checkoutId: string; unitId: string; unitNumber: string; partName: string; workOrderId?: string | null; workOrderNumber?: string | null;
  outAt: string; dueBackAt?: string | null; overdue?: boolean };

/** One of my qualifications (0.41.0): the record that matters today, with my state for it. `name` is in the phone's language. */
export type MyQualification = { qualificationId: string; name: string; nameAr?: string | null; kind: string; number?: string | null; issuedOn: string; expiresOn?: string | null;
  state: string; daysLeft?: number | null; fileIds: string[] };

/** A serial unit fitted to one of a job's assets (0.24.0). */
export type TechUnit = { id: string; assetNumber: string; serialNumber?: string | null; partId: string; partName?: string | null; fittedToId: string };
/** A serial unit in a store of my sites (0.24.0), for fitting offline. */
/** 0.34.0: condition (never empty in the bundle; an older copy has none). */
export type StockUnit = { id: string; assetNumber: string; serialNumber?: string | null; partId: string; storeId: string; condition?: import('@/pages/inventory/units').UnitCondition;
  /** 0.41.0: a unit of a tool part (it is checked out, never fitted), and who has it out now (empty while it is in the crib). */
  isTool?: boolean; outTo?: string | null };

/** A request for parts on a job (0.34.0): state is as the server works it out (used once done, ready after Mark ready); mine is true for my own requests. Cancelled ones are not sent. */
export type PartRequestMark = { id: string; quantity: number; status: 'Open' | 'Done'; state: 'requested' | 'ready' | 'used'; mine: boolean };
export type PlannedLine = { id: string; partId: string; storeId?: string | null; quantity: number; issued: number; staged?: number; requests?: PartRequestMark[] };
export type UsedPart = { partId: string; storeId: string; issued: number };

/** A part as the phone keeps it (GET /api/tech/stock, 0.11.0): stock and bin in each store of my sites. */
export type StockPart = {
  id: string; partNumber: string; name: string; /** 0.29.2: the name in the other language, for search. */ otherName?: string | null; unitOfMeasure: string; barcode?: string | null; isShelfItem: boolean; allowNegativeStock: boolean;
  photoId?: string | null; levels: { storeId: string; onHand: number; reserved: number; bin?: string | null }[];
  /** 0.24.0: its stock is serial units: fitted and removed, not used by quantity. */
  isSerialTracked?: boolean;
  /** 0.34.0: a kit (its parts are issued with it). */
  isKit?: boolean;
};

/** Parts, stores, cancel reasons, PM checklists, open counts and (to receive) open purchase orders, for working offline. */
export type TechStock = {
  stores: { id: string; code: string; name: string; siteId: string }[];
  parts: StockPart[];
  cancelReasons: { id: string; name: string }[];
  pmTasks: { id: string; code: string; name: string; otherName?: string | null; steps: string[] }[];
  /** 0.34.0: kind is Full or Cycle; items are a cycle count's parts to count, already in bin order (an older copy has neither). */
  counts: { id: string; name: string; storeId: string; kind?: 'Full' | 'Cycle'; items?: string[] }[];
  /** 0.34.0: units show their condition beside the serial (Settings > Inventory); an older copy has no flag. */
  trackUnitCondition?: boolean;
  /** 0.24.0: serial units in store at my sites (the newest 500). */
  units?: StockUnit[];
  purchaseOrders: { id: string; number: string; supplier: string; lines: { id: string; lineNumber: number; partId: string; description: string; unitOfMeasure?: string | null; outstanding: number; storeId?: string | null; packSize?: number }[] }[] | null;
};

export type TechBundle = {
  /** 0.21.0: the organization's names for the fixed lists. */
  listLabels?: import('@/api/types').ListLabels;
  employeeId: string; userId: string; jobs: TechJob[];
  failureCodes: { id: string; code: string; name: string }[];
  /** Symptoms and remedies (0.14.0), and the codes most often recorded together, for ordering offline. */
  symptoms?: { id: string; code: string; name: string }[]; remedies?: { id: string; code: string; name: string }[];
  codePairs?: import('@/components/codes').CodePairs;
  /** requiredCodes (0.31.0): the codes completing needs; an older server sends only failureCodeOnBreakdown. */
  completionRules: { notes: boolean; labour: boolean; allSteps: boolean; failureCodeOnBreakdown: boolean; holdNote?: boolean; readings?: boolean;
    requiredCodes?: import('@/api/types').RequiredCodes | null };
  /**
   * The code history behind the suggestion chips (0.31.0), shared by the jobs: rows per asset, model key and category (a job reads the
   * entries under its historyKey), the organization's rows, and each asset's last finished jobs. A key with no history has no entry.
   */
  codeHistory?: {
    assets: Record<string, HistoryRow[]>; models: Record<string, HistoryRow[]>; categories: Record<string, HistoryRow[]>;
    organization: HistoryRow[]; lastJobs: Record<string, import('@/api/types').LastJob[]>;
  };
  /** The measurement points the jobs' steps use (0.13.0): the phone judges a reading as it is typed. */
  points?: TechPoint[];
  /** What this person may do on the phone (0.11.0). */
  can?: { logForOthers: boolean; cancel: boolean; createWorkOrders: boolean; issueStock?: boolean;
    /** 0.40.0: put locks on, check, take them off and sign off. */ lockout?: boolean;
    /** 0.41.0: check tools out and return them; log hours for a crew (the right, or leading a job's team). */ tools?: boolean; logCrew?: boolean };
  /** 0.41.0: my qualifications and the tools out to me; missing from older servers. */
  myQualifications?: MyQualification[]; myTools?: MyTool[];
  /** The AI assistant (0.15.0): "Fill with AI" on the completion sheet; missing from 0.14 servers. */
  ai?: { enabled: boolean };
  /** "Read nameplate" (0.32.0): readings are available and the person may record nameplates; missing from older servers. */
  nameplate?: { enabled: boolean };
  /** My day (0.19.0): my hours of the last 30 days on every work order, and my available hours for those days and today. */
  myDay?: {
    labour: { workOrderId: string; number: string; title: string; workDate: string; hours: number; overtimeHours: number }[];
    available: { day: string; hours: number; away: string[] }[];
  };
};

/**
 * The phone's map (GET /api/tech/map, 0.42.0), kept beside the bundle and places for offline use. Rows are the server's tuples (docs/API.md);
 * `src` is where a point came from (`SRC` in map/layers.ts). Jobs list every job of the bundle, with null lat, lng and src when it has no point.
 */
export type TechMapJob = [workOrderId: string, lat: number | null, lng: number | null, src: number | null, fromKm: number | null, toKm: number | null, linear: boolean];
/** A round's visible asset, by sequence; null lat, lng and src when it has no point. */
export type TechMapRoundAsset = [workOrderId: string, assetId: string, lat: number | null, lng: number | null, src: number | null];
/** An asset with a position of its own (a linear asset's first line point counts). */
export type TechMapAsset = [assetId: string, lat: number, lng: number, linear: boolean];
/** A location or site with a position of its own. */
export type TechMapPlace = [id: string, lat: number, lng: number];
export type TechMapLine = [assetId: string, startKm: number, endKm: number, points: [number, number][]];
/** My latest check-in on a job: when, how far from the job's point, whether it was near. Never a position. */
export type TechMapCheckIn = [workOrderId: string, at: string, distanceM: number, near: boolean];
export type TechMapData = {
  styleUrl: string;
  checkIn: { on: boolean; radiusM: number };
  /** What I may do from the map: set an asset's or a location's position, check in. */
  can: { assetPosition: boolean; locationPosition: boolean; checkIn: boolean };
  jobs: TechMapJob[]; roundAssets: TechMapRoundAsset[];
  assets: TechMapAsset[]; locations: TechMapPlace[]; sites: TechMapPlace[]; lines: TechMapLine[];
  checkIns: TechMapCheckIn[];
};

/** The assets, locations and meters of my sites (GET /api/tech/places), for scanning offline. */
export type TechPlaces = {
  /** 0.29.5: the names of my sites (an older cached copy lacks it). */
  sites?: { id: string; name: string }[];
  /** 0.28.0: name in the phone's language; otherName the other language's (for searching), when there is one. */
  assets: { id: string; assetNumber: string; name: string; otherName?: string | null; barcode?: string | null; siteId: string; locationId?: string | null; notesToTechnician?: string | null }[];
  locations: { id: string; name: string; otherName?: string | null; path?: string | null; siteId: string; notesToTechnician?: string | null }[];
  meters: { id: string; assetId: string; name: string; unit: string; currentReading?: number | null; lastReadAt?: string | null }[];
};
