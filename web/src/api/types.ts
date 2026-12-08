import type { HomeCard } from '@/pages/home/cards';
import type { SlaState } from '@/components/sla';
import type { WorkingDay } from '@/components/workingHours';
import type { Support } from '@/support';

export type Paged<T> = { items: T[]; total: number; page: number; pageSize: number };
export type AssetStatus = 'Active' | 'Inactive' | 'InStorage' | 'UnderRepair' | 'Disposed';
export type Criticality = 'Low' | 'Medium' | 'High' | 'Critical';
export type LocationType = 'Area' | 'Building' | 'Floor' | 'Room' | 'Zone' | 'ProductionLine' | 'Space' | 'Other';
export type WarrantyType = 'None' | 'Warranty' | 'ServiceContract';
export type CustomFieldType = 'Text' | 'Number' | 'Date' | 'Select' | 'Boolean' | 'LongText';

export const ASSET_STATUSES: AssetStatus[] = ['Active', 'Inactive', 'InStorage', 'UnderRepair', 'Disposed'];
export const CRITICALITIES: Criticality[] = ['Low', 'Medium', 'High', 'Critical'];
export const LOCATION_TYPES: LocationType[] = ['Area', 'Building', 'Floor', 'Room', 'Zone', 'ProductionLine', 'Space', 'Other'];
export const WARRANTY_TYPES: WarrantyType[] = ['None', 'Warranty', 'ServiceContract'];
export const FIELD_TYPES: CustomFieldType[] = ['Text', 'LongText', 'Number', 'Date', 'Select', 'Boolean'];

export type Terminology = { site: string; sites: string; location: string; locations: string; asset: string; assets: string };
/** 0.21.0: an organization's wording for one value of a fixed list (names, colour, order, hidden). */
export type ListLabel = { name?: string | null; nameAr?: string | null; color?: string | null; order?: number | null; hidden?: boolean };
export type ListKey = 'workType' | 'priority' | 'assetStatus' | 'criticality';
export type ListLabels = Partial<Record<ListKey, Record<string, ListLabel>>>;

export type TenantSettings = {
  /** 0.21.0 */
  listLabels?: ListLabels; restartNumbersYearly?: boolean;
  terminology: Terminology; terminologyArabic?: Terminology; defaultLanguage?: 'en' | 'ar'; assetNumberPrefix: string; assetNumberPadding: number; autoNumberAssets: boolean;
  workOrderNumberPrefix: string; workRequestNumberPrefix: string; requireCompletionNotes: boolean; autoGeneratePm: boolean;
  purchaseOrderNumberPrefix: string; purchaseRequestNumberPrefix?: string; purchaseRequestRecipientIds?: string[]; defaultTaxPercent: number; currency: string; dateFormat: string; timeZone: string;
  requireLaborToComplete: boolean; requireAllTasksDone: boolean; requireFailureCodeForBreakdowns: boolean; autoStartWork: boolean;
  /** Smart checklists (0.13.0): what a failed step raises by default, its template, and readings needed to complete. */
  followUpDefault?: FollowUpKind; followUpTemplateId?: string | null; requireReadingSteps?: boolean;
  /** The organization's logo (0.14.0): when it was uploaded, or null when there is none. */
  logoVersion?: number | null;
  /** The AI assistant (0.15.0): on for this organization, and its monthly limit (empty = the server's ceiling). */
  aiEnabled?: boolean; aiMonthlyLimit?: number | null;
  /** Nameplate readings a month (0.32.0): empty = the server's readings ceiling, 0 = off. And the mains frequency, 50 or 60 Hz. */
  aiNameplateLimit?: number | null; mainsFrequency?: 50 | 60;
  /** Manual readings a month (0.39.0): empty = the server's manual ceiling, 0 = off. */
  aiManualLimit?: number | null;
  emailEnabled: boolean; disabledEmails: string[];
  /** Who gets each work and request e-mail (0.10.0): event key → recipient kinds; an event not listed uses its defaults. */
  emailRecipients?: Record<string, string[]>;
  /** Actions that need a comment (0.10.0): reject, refuse, hold, reopen, cancel; completing follows requireCompletionNotes. */
  commentRequiredFor?: string[];
  pmSkipAssetStatuses: AssetStatus[]; pmNonWorkingDays: DayName[]; pmNoStacking: boolean;
  /** Response and completion targets per priority, in minutes (0.5.0). */
  slaTargets: SlaTarget[]; dailyCapacityHours: number;
  /** The organization's weekly working hours (0.9.0); empty = every day from 08:00 for dailyCapacityHours. */
  workingHours?: WorkingDay[];
  /** The code check (0.31.0): doubtful codes are flagged for supervisors; on unless switched off. */
  codeCheckEnabled?: boolean;
  /** Which codes work must carry before it can be completed (0.31.0); null = the older "cause on breakdown work" rule. */
  requiredCodes?: RequiredCodes | null;
  /** 0.34.0: cycle counting, ABC classes and unit condition, and the prefix of transfer shipments. */
  inventory?: InventorySettingsValues; shipmentNumberPrefix?: string;
  /** 0.42.0: maps for the organization (shown only when the server also has a map style), the phone's check-in, and its radius in metres. */
  maps?: { on: boolean; checkIn: boolean; checkInRadiusM: number };
};
/** 0.34.0: cycle counting and unit condition. dailyLines is store id → lines a day (a store not listed keeps up with the intervals). */
export type InventorySettingsValues = {
  cycleCounting: boolean; cycleCountingSince?: string | null; abcShareA: number; abcShareB: number; intervalA: number; intervalB: number; intervalC: number;
  dailyLines: Record<string, number>; trackUnitCondition: boolean; refurbishedRate: number; usedRate: number;
};
/** 0.34.0: one store's classed lines and the lines a day that keep up with the intervals. */
export type KeepUp = { storeId: string; code: string; levelsA: number; levelsB: number; levelsC: number; keepUp: number };
/** The codes a work order needs to complete: which of the three, for which kinds of work, and for any work where the asset was down. */
export type RequiredCodes = { symptom: boolean; cause: boolean; remedy: boolean; workTypes: WorkType[]; whenAssetWasDown: boolean };
export type SlaTarget = { priority: WorkPriority; respondMinutes?: number | null; completeMinutes?: number | null };
/** Deadlines of one record and where it stands against them. */
export type SlaView = { response: SlaState; completion: SlaState; respondBy?: string | null; dueAt?: string | null; respondedAt?: string | null };
export type EmailStatusInfo = {
  available: boolean; allowed: boolean; slug: string; from?: string; enabled: boolean; events: string[];
  grid: { key: string; applicable: string[]; defaults: string[] }[];
};
/** A request type (0.10.0): default trade and priority, recipients, optional automatic approval. */
export type RequestType = {
  id: string; code: string; name: string; isActive: boolean; defaultTradeId?: string | null; defaultPriority?: WorkPriority | null;
  recipientIds: string[]; autoApprove: boolean; teamId?: string | null;
  /** 0.28.0: the Arabic name, raw as stored. */ nameAr?: string | null;
};
/** When the work may be done (0.10.0). */
export type AccessWindow = { start: string; end: string; note?: string | null };
/** The requester's answer to finished work (0.10.0). */
export type RequestFeedback = { id?: string; accepted: boolean; rating?: number | null; comment?: string | null; byName?: string | null; answeredAt: string; viaLink?: boolean };
/** A message on a request's thread (0.10.0). */
export type RequestComment = { id: string; body: string; userName?: string | null; byRequester: boolean; createdAt: string };
export type EmailLogItem = {
  id: string; createdAt: string; sentAt?: string; eventKey: string; toAddress: string; subject: string; status: 'Pending' | 'Sent' | 'Failed'; attempts: number; lastError?: string;
};
export type Me = {
  user: { id: string; fullName: string; email: string; jobTitle?: string; language: 'en' | 'ar'; languageChoice?: 'en' | 'ar' | null };
  tenant: { id: string; name: string; slug: string; settings: TenantSettings };
  permissions: string[];
  /** Set when the account is linked to an employee: the technician view is for them. */
  employeeId?: string | null;
  /** The sites this person may see (for the switch), whether they are limited, and the site this request was narrowed to (0.9.0). */
  access?: { limited: boolean; branches: boolean; sites: { id: string; code: string; name: string; isActive: boolean }[]; siteId?: string | null };
  /** The home page cards of all the person's roles and the menu items they hide (0.22.0). */
  home?: { cards: HomeCard[]; hiddenModules: string[] };
  /** The organization's subscription (0.29.4); the app shows a banner while it is read-only. */
  subscription?: { state: string; endsOn: string | null; readOnlyUntil: string | null; setup?: boolean; shadow?: boolean; lastCopyAt?: string | null; practice?: boolean };
  /** 0.30.1: set only on a CWorks operator's own support session. */
  support?: Support | null;
  /** 0.30.1: the operators of CWorks support visits open in this organization now (everyone signed in gets it). */
  supportVisits?: string[];
  /** 0.30.0: whether this person uses two-step, must, and should see the weekly reminder to administrators. */
  twoStep?: { enabled: boolean; required: boolean; nudge: boolean };
  /** 0.41.0: the organization has a tool part, so Inventory shows its Tools page. */
  toolParts?: boolean;
  /** 0.42.0: the server's map style, or null when the server has none (maps are then off everywhere). */
  maps: { styleUrl: string } | null;
};

/** 0.42.0: one signed-in device of the organization (Settings > Phones and devices). `push` says it can be sent notifications. */
export type DeviceRow = {
  id: string; userId: string; personName: string; email: string | null; deviceName: string; appVersion: string | null; viewVersion: string | null;
  createdAt: string; lastSeenAt: string; lastSyncAt: string | null; pendingActions: number; push: boolean; country: string | null;
};

export type Site = {
  id: string; code: string; name: string; address?: string; city?: string; country?: string; timeZone?: string;
  latitude?: number; longitude?: number; notes?: string; isActive: boolean; locationCount: number; assetCount: number; rowVersion: string;
  /** The site's own settings (0.9.0); empty values use the organization's. */
  settings?: SiteSettings;
};
export type SiteSettings = {
  assetNumberPrefix?: string | null; workOrderNumberPrefix?: string | null; workRequestNumberPrefix?: string | null; purchaseOrderNumberPrefix?: string | null; purchaseRequestNumberPrefix?: string | null; purchaseRequestRecipientIds?: string[];
  workingHours?: WorkingDay[] | null; defaultStoreId?: string | null; requestRecipientIds?: string[]; emailSenderName?: string | null;
};
export type HierarchySite = { id: string; code: string; name: string; isActive: boolean; assetCount: number };
export type HierarchyLocation = {
  id: string; siteId: string; parentId?: string | null; code: string; name: string; type: LocationType;
  criticality: Criticality; isActive: boolean; assetCount: number;
  /** 0.29.2: the name in the other language (null when there is none), so a search finds the place by either. */
  otherName?: string | null;
};
export type Hierarchy = { sites: HierarchySite[]; locations: HierarchyLocation[] };
export type LocationDetail = {
  /** 0.28.0: Arabic texts, raw as stored. */ nameAr?: string | null; notesToTechnicianAr?: string | null;
  id: string; siteId: string; site: { id: string; code: string; name: string }; parentId?: string | null; code: string; name: string;
  type: LocationType; criticality: Criticality; description?: string; notesToTechnician?: string; latitude?: number; longitude?: number;
  isActive: boolean; depth: number; createdAt: string; updatedAt?: string; ancestors: { id: string; code: string; name: string }[];
  childCount: number; assetCount: number; subtreeAssetCount: number; rowVersion: string; costCentreId?: string | null;
  /** 0.42.0: how the stored position was set, how good a phone's fix was, when; and the point the map uses (own or inherited). */
  positionSource?: PositionSource | null; positionAccuracyM?: number | null; positionSetAt?: string | null; position?: MapPosition | null;
};

/** 0.42.0: how a stored position was set. */
export type PositionSource = 'Typed' | 'Map' | 'Gps' | 'Import';
/**
 * 0.42.0: the point a record shows on the map, resolved by the server: `src` is where it came from (1 spot, 2 chainage, 3 asset, 4 parent
 * asset, 5 location, 6 site) and `from` names the parent, location or site it was inherited from (null for its own).
 */
export type MapPosition = { lat: number; lng: number; src: number; from: string | null };

export type AssetListItem = {
  id: string; assetNumber: string; name: string; categoryId?: string; categoryName?: string; categoryColor?: string;
  siteId: string; siteName: string; locationId?: string; locationName?: string; locationPath?: string;
  parentAssetId?: string; parentAssetNumber?: string; status: AssetStatus; criticality: Criticality;
  manufacturer?: string; model?: string; serialNumber?: string; commissionedOn?: string; warrantyExpiresOn?: string;
  customFields: Record<string, string | null>; updatedAt?: string;
  /** When the asset's open stop began; empty while it runs. */
  downSince?: string | null;
};
export type AssetDetail = {
  /** 0.28.0: Arabic texts, raw as stored. */ nameAr?: string | null; notesToTechnicianAr?: string | null;
  onlyWhenStopped?: boolean; costCentreId?: string | null;
  /** 0.21.0 */
  brandId?: string | null; modelId?: string | null; groupIds?: string[];
  id: string; assetNumber: string; name: string; description?: string; categoryId?: string;
  category?: { id: string; code: string; name: string; color?: string; downtimeCostPerHour?: number | null }; siteId: string; site: { id: string; code: string; name: string };
  locationId?: string; locationTrail: { id: string; code: string; name: string }[]; parentAssetId?: string;
  parentAsset?: { id: string; assetNumber: string; name: string }; status: AssetStatus; criticality: Criticality;
  manufacturer?: string; model?: string; serialNumber?: string; barcode?: string; operationNumber?: string;
  commissionedOn?: string; disposedOn?: string; purchasePrice?: number; currentValue?: number; salvageValue?: number;
  expectedLifeYears?: number; downtimeCostPerHour?: number; warrantyType: WarrantyType; warrantyExpiresOn?: string;
  warrantyNotes?: string; notes?: string; notesToTechnician?: string; customFields: Record<string, string | null>;
  childCount: number; primaryImageId?: string; createdAt: string; createdBy?: string; updatedAt?: string; updatedBy?: string;
  legacyRef?: string; rowVersion: string;
  runsHoursPerDay: number; runsOn: DayName[]; downSince?: string | null;
  /** 0.24.0: a unit of a serial-tracked part — its part, its store when in one, its end of life and where it is. */
  partId?: string | null; partNumber?: string | null; partName?: string | null; storeId?: string | null; storeName?: string | null; endOfLifeOn?: string | null;
  unitState?: UnitState | null;
  /** 0.32.0: "Also on the plate" (printed text with no field), and the latest saved reading's first photo. */
  nameplateText?: string | null; nameplatePhotoId?: string | null;
  /** 0.37.0: the criticality assessment (four consequence ratings and the likelihood, 1 to 5 or null), and the health inputs. */
  assessed?: boolean; safetyConsequence?: number | null; productionConsequence?: number | null; costConsequence?: number | null; environmentConsequence?: number | null;
  failureLikelihood?: number | null; replacementCost?: number | null; ageAdjustYears?: number | null;
  /** 0.42.0: the asset's own position and how it was set; a linear asset's chainage range (km) and line ([lat, lng] pairs); the map's point. */
  latitude?: number | null; longitude?: number | null;
  positionSource?: PositionSource | null; positionAccuracyM?: number | null; positionSetAt?: string | null;
  startChainageKm?: number | null; endChainageKm?: number | null; linePoints?: [number, number][] | null;
  position?: MapPosition | null;
};

/** 0.37.0: asset health, criticality and risk. */
export type HealthBand = 'good' | 'fair' | 'poor' | 'veryPoor' | 'failing';
export type RiskBand = 'low' | 'medium' | 'high' | 'veryHigh';
export type ContributorKey = 'age' | 'pm' | 'breakdowns' | 'readings' | 'backlog' | 'downtime' | 'cost' | 'steps';
/** One contributor of the score; `facts` carries what the calculation saw (the cost facts hold only `ratio` unless the person may see money). */
export type HealthContributor = { key: ContributorKey | string; score: number | null; weight: number; pointsLost: number; facts: Record<string, unknown> | null };
export type HealthRatings = { safety: number | null; production: number | null; cost: number | null; environment: number | null; likelihood: number | null };
export type AssetHealthDetail = {
  asOf: string; health: number | null; band: HealthBand | null; likelihood: number | null; consequence: number; consequenceSource: 'assessment' | 'level';
  risk: number | null; riskBand: RiskBand | null; contributors: HealthContributor[];
  assessment: HealthRatings & { assessed: boolean; criticality: Criticality };
  effectiveAge?: number | null; expectedLife?: number | null; endOfLife?: string | null; mrr?: number | null; mrrSource?: 'replacement' | 'purchase' | null; mrrFlag?: boolean;
  /** Only for people who may see work-order costs. */
  money?: { c1: number; c0: number; replacementCost: number | null };
  trend: { day: string; health: number | null; risk: number | null }[];
};
/** An asset that has not been calculated yet comes back as just `{ asOf: null }`. */
export type AssetHealthResponse = AssetHealthDetail | { asOf: null };
/** 0.37.0: the Asset health page. The map has 25 cells (consequence 1 to 5 across, likelihood 1 to 5 up), counts per risk band and the assets not scored. */
export type HealthMapCell = { consequence: number; likelihood: number; count: number };
export type HealthMap = { asOf: string | null; cells: HealthMapCell[]; bands: Record<RiskBand, number>; notScored: number };
/** 0.39.0: failure modes (FMEA). The server writes the enums by name. */
export type RpnBandName = 'High' | 'Medium' | 'Low';
export const FMEA_STRATEGIES = ['Inspect', 'ConditionCheck', 'Service', 'Replace', 'Test', 'RunToFailure', 'Redesign'] as const;
export type FmeaStrategy = (typeof FMEA_STRATEGIES)[number];
export type FailureModeSource = 'Manual' | 'AiDraft';
/** One category on the failure modes page: the worst RPN (with its band), how many modes are High or Severity 9+, and how many tasks became templates. */
export type FmeaCategoryRow = { id: string; code: string; name: string; modes: number; highestRpn: number | null; highestBand: RpnBandName | null; high: number; severe: number; tasksAdopted: number; tasks: number };
export type FailureModeRow = {
  id: string; sequence: number; name: string; nameAr: string | null; severity: number; occurrence: number; detection: number; rpn: number; band: RpnBandName; severe: boolean;
  codes: number; breakdowns: number; tasksAdopted: number; tasks: number; isActive: boolean;
};
export type FmeaListResponse = { categoryId: string; categoryCode: string; categoryName: string; rows: FailureModeRow[] };
export type FailureModeCodeView = { id: string; code: string; name: string; isActive: boolean };
export type FmeaTemplateLink = { id: string; code: string; name: string };
/** A step of a recommended task: text, what it asks for (check, number or text here), and a unit for a number. */
export type FmeaStep = { description: string; descriptionAr?: string | null; type: 'Check' | 'Number' | 'Meter' | 'Text'; unit?: string | null };
export type FailureModeTaskView = {
  id: string; sequence: number; description: string; descriptionAr: string | null; strategy: FmeaStrategy; frequency: number | null; unit: FrequencyUnit | null; tradeId: string | null;
  estimatedHours: number | null; steps: FmeaStep[]; template: FmeaTemplateLink | null;
};
/** The 12-month breakdowns on a category's counted assets that have one of the linked cause codes (organization-wide), and the occurrence they suggest (null: nothing to go on). */
export type FmeaHistoryView = { breakdowns: number; countedAssets: number; perAssetYear: number | null; suggestedOccurrence: number | null };
export type FailureModeDetail = {
  id: string; assetCategoryId: string; sequence: number; name: string; nameAr: string | null; effect: string | null; causes: string | null; controls: string | null;
  severity: number; occurrence: number; detection: number; rpn: number; band: RpnBandName; severe: boolean; isActive: boolean; source: FailureModeSource;
  codes: FailureModeCodeView[]; tasks: FailureModeTaskView[]; history: FmeaHistoryView; rowVersion: string;
};
export type FailureModeTaskInput = {
  id?: string | null; description: string; descriptionAr?: string | null; strategy: FmeaStrategy; frequency?: number | null; unit?: FrequencyUnit | null; tradeId?: string | null;
  estimatedHours?: number | null; steps?: FmeaStep[] | null;
};
export type FailureModeInput = {
  assetCategoryId: string; name: string; nameAr?: string | null; effect?: string | null; causes?: string | null; controls?: string | null; severity: number; occurrence: number; detection: number;
  isActive?: boolean; failureCodeIds?: string[] | null; tasks?: FailureModeTaskInput[] | null; rowVersion?: string | null;
};
// ---------------- Make template and PMs, manuals and the AI's proposals (0.39.0) ----------------
export type AdoptAsset = { id: string; assetNumber: string; name: string };
export type AdoptSite = { siteId: string; siteName: string; assets: AdoptAsset[] };
/** The PM style by the name the server reads (the screen keeps 'perAsset' / 'roundPerSite' to itself). */
export type AdoptStyleName = 'PerAsset' | 'RoundPerSite';
export type AdoptInput = {
  existingTemplateId: string | null; code: string | null; name: string | null; assetIds: string[] | null; style: AdoptStyleName; frequency: number | null; unit: FrequencyUnit | null;
  startDate: string | null; leadDays: number | null;
};
export type AdoptRef = { id: string; code: string };
export type AdoptResult = { template: AdoptRef; schedules: AdoptRef[] };
export type FmeaProposalKind = 'Draft' | 'Manual';
export type FmeaProposalStatus = 'Queued' | 'Reading' | 'Ready' | 'Failed' | 'Closed';
export type FmeaItemKind = 'Mode' | 'Template';
export type FmeaItemState = 'Open' | 'Added' | 'Dismissed';
export type FmeaProposalRow = {
  id: string; kind: FmeaProposalKind; status: FmeaProposalStatus; attachmentId: string | null; fileName: string | null; requestedByName: string; createdAt: string;
  error: string | null; canRetry: boolean; open: number; added: number; dismissed: number;
};
/** One proposed row; its `payload` is the checked draft as stored (a {@link FmeaModeDraft} for a Mode, a {@link ManualTemplateDraft} for a Template). */
export type FmeaItemView = { id: string; sequence: number; kind: FmeaItemKind; state: FmeaItemState; payload: unknown; createdId: string | null };
export type FmeaProposalDetail = {
  id: string; kind: FmeaProposalKind; status: FmeaProposalStatus; assetCategoryId: string; categoryCode: string; attachmentId: string | null; fileName: string | null;
  pageCount: number | null; error: string | null; items: FmeaItemView[];
};
export type FmeaTaskDraft = { description: string; strategy: FmeaStrategy; frequency: number | null; unit: FrequencyUnit | null; estimatedHours: number | null; steps: FmeaStep[] };
export type FmeaModeDraft = {
  name: string; effect: string | null; causes: string | null; controls: string | null; severity: number; occurrence: number; detection: number; ratingReason: string | null;
  failureCodeIds: string[]; tasks: FmeaTaskDraft[]; alreadyInFmea: boolean;
};
export type ManualStepDraft = { text: string; type: FmeaStep['type']; unit: string | null; page: number | null };
export type ManualTemplateDraft = {
  name: string; frequency: number | null; unit: FrequencyUnit | null; trade: string | null; estimatedHours: number | null; page: number | null; quote: string | null; steps: ManualStepDraft[];
};
/** A ticked template row of "Add ticked" on a manual reading, as the server reads it. */
export type ManualAddRow = { itemId: string; code: string; name: string; failureModeId: string | null; pageNumbers: boolean };
export type LinkedModesRow = { failureCodeId: string; modes: string[] };
/** One line of the ranked list; `band` is the health band, `riskBand` the risk band. */
export type HealthListRow = {
  assetId: string; assetNumber: string; name: string; siteName: string; categoryName: string | null; criticality: Criticality; consequence: number;
  health: number | null; band: HealthBand | null; likelihood: number | null; risk: number | null; riskBand: RiskBand | null;
  topContributor: ContributorKey | null; endOfLife: string | null; mrr: number | null; mrrFlag: boolean;
};
export type HealthListResponse = { total: number; rows: HealthListRow[] };
export type HealthTrendDay = { day: string; low: number; medium: number; high: number; veryHigh: number; averageHealth: number | null };
export type HealthQueueKey = 'no-install-date' | 'no-expected-life' | 'not-assessed' | 'missing-specifications' | 'below-what-stops';
export type HealthQuality = {
  counts: { noInstallDate: number; noExpectedLife: number; notAssessed: number; missingSpecifications: number; belowWhatStops: number };
  rows: { assetId: string; assetNumber: string; name: string; siteName: string }[];
};
/** Settings > Asset health: eight weights (the contributors' order), 25 levels (likelihood-major) and the replace-or-repair threshold. */
export type HealthSettingsDoc = { weights: number[]; matrix: Criticality[]; mrrFlagPercent: number };
export type HealthRunResult = { assets: number; scored: number; seconds: number };
export type HealthSaveResult = { relevelled: number; recalculated: HealthRunResult | null };
export type AssetLinkItem = { linkId: string; assetId: string; assetNumber: string; name: string; consequence: number; status: AssetStatus; note?: string | null };
export type AssetStop = { assetId: string; assetNumber: string; name: string; consequence: number; depth: number };
export type AssetLinks = {
  feeds: AssetLinkItem[]; drives: AssetLinkItem[]; fedBy: AssetLinkItem[]; drivenBy: AssetLinkItem[]; backsUp: AssetLinkItem[]; backedUpBy: AssetLinkItem[]; stops: AssetStop[];
};
export type AssetLinkKind = 'Feeds' | 'Drives' | 'BacksUp';
export type DowntimeSource = 'Request' | 'WorkOrder' | 'Manual';
/** A stop of an asset: no end while it is still down. */
export type DowntimeStop = {
  id: string; startedAt: string; endedAt?: string | null; hours: number; reason?: string | null; source: DowntimeSource; sourceNumber?: string | null;
  links: { kind: 'request' | 'workOrder'; id: string; number: string }[];
};
export type AssetDowntime = {
  downSince?: string | null; runsHoursPerDay: number; runsOn: DayName[];
  availability30?: number | null; plannedHours30: number; downHours30: number; stops: DowntimeStop[];
};
export type AssetPartLine = { partId: string; partNumber: string; name: string; unitOfMeasure: string; quantity: number; note?: string | null };
export type Category = { id: string; code: string; name: string; description?: string; color?: string; isActive: boolean; assetCount: number; downtimeCostPerHour?: number | null; expectedLifeYears?: number | null;
  /** 0.28.0: the Arabic name, raw as stored. */ nameAr?: string | null };
export type CustomField = {
  id: string; entityType: string; key: string; label: string; dataType: CustomFieldType; options: string[];
  isRequired: boolean; sortOrder: number; categoryIds: string[]; showInList: boolean;
  /** 0.32.0: a specification (any type); unit and range are for Number fields. `starterKey` is set only by attaching a template. */
  isSpecification?: boolean; unit?: string | null; min?: number | null; max?: number | null; labelAr?: string | null; starterKey?: string | null;
};
/** An asset custom field to print on a job card: its label and the asset's value (0.23.0; shared by the print and specs helpers in 0.32.0). */
export type PrintedField = { key: string; label: string; value?: string | null };
/** A specification template (0.32.0), already in the reader's language. */
export type SpecStarterRating = { key: string; label: string; type: CustomFieldType; unit: string | null; options: string[] | null };
export type SpecStarter = { key: string; name: string; ratings: SpecStarterRating[] };
/** A nameplate reading (0.32.0): one press of Read nameplate, from the photos to the proposal the person checks. */
export type NameplateStatus = 'Draft' | 'Queued' | 'Reading' | 'Ready' | 'Failed' | 'Saved' | 'Discarded';
export type ProposalRowState = 'New' | 'Check' | 'Same' | 'Differs' | 'NotOnPlate';
/**
 * One review row. `field` is "brand", "model", "serial" or a custom field key; `label` is already in the reader's language.
 * `current` and `proposed` are stored forms ("15", "400/690", "380..415"); `display` is the plate's value as shown in the field's unit
 * ("14.9 kW") and `asPrinted` the plate's own wording ("20 hp").
 */
export type ProposalRow = {
  field: string; label: string; current: string | null; proposed: string | null; display: string | null; asPrinted: string | null;
  state: ProposalRowState; ticked: boolean; converted: boolean; outOfRange: boolean; matchedId: string | null; isNewListEntry: boolean;
};
export type Proposal = { rows: ProposalRow[]; alsoOnPlate: string };
export type NameplateReadingView = {
  id: string; assetId: string; status: NameplateStatus; photoIds: string[]; proposal: Proposal | null;
  /** Already translated. */ failure: string | null;
  canDiscard: boolean; createdAt: string; requestedByName: string; clientId?: string | null;
};
/** What a Save sends: the ticked values only; `alsoOnPlate` "" clears the text, null leaves it. */
export type NameplateSaveInput = { values: { field: string; value: string | null; matchedId: string | null }[]; alsoOnPlate: string | null };
export type Attachment = { id: string; fileName: string; contentType: string; size: number; description?: string; isPrimaryImage: boolean; createdAt: string; createdBy?: string };
export type AuditItem = {
  id: string; action: string; changes?: string; userName?: string; timestamp: string;
  /** 0.25.0: where the change came from, the action it was part of, and the row it was on (a child line of the record, e.g. a labour line). */
  source?: 'Web' | 'Phone' | 'Import' | 'API' | 'Job'; changeId?: string; entityType?: string; entityId?: string;
};
export type Transfer = { id: string; transferredAt: string; reason?: string; fromSite?: string; fromLocation?: string; toSite?: string; toLocation?: string; transferredBy?: string };
export type User = {
  id: string; fullName: string; email: string; jobTitle?: string; phone?: string; isActive: boolean; lastLoginAt?: string; createdAt: string;
  roles: { roleId: string; name: string }[]; purchaseApprovalLimit?: number | null;
  /** Sites this person may see (empty = every site) and branches of the location tree they are limited to (0.9.0). */
  siteIds?: string[]; locationIds?: string[]; /** Places given to the person that no longer exist (the server says; the editor may not see every place). */ deletedLocationIds?: string[];
  /** When this sign-in was anonymised (0.25.0); it stays closed. */
  anonymisedAt?: string | null;
  /** Invited, and has not chosen a password yet (0.29.4). */
  invited?: boolean;
  /** A service account (0.26.0): an account for a system, which API keys act as. */
  isServiceAccount?: boolean;
};
/** A named group of technicians that work can be given to (0.9.0). */
export type Team = {
  id: string; code: string; name: string; siteId?: string | null; siteName?: string | null; color?: string | null; memberIds: string[]; isActive: boolean; rowVersion: string;
  /** 0.41.0: the team's lead (one of its active members) and its crew type. */
  leadEmployeeId?: string | null; leadName?: string | null; crewTypeId?: string | null;
};
export type Role = {
  id: string; name: string; description?: string; isSystem: boolean; permissions: string[]; userCount: number;
  /** Its home page cards, its hidden menu items and the lists it has default columns on (0.22.0). */
  home?: HomeCard[] | null; hiddenModules?: string[]; defaultColumns?: string[];
};
export type PermissionInfo = { code: string; group: string; name: string };
export type Dashboard = {
  work: WorkDashboard;
  totals: { sites: number; locations: number; assets: number; criticalAssets: number; underRepair: number; warrantyExpiring90: number; assetValue: number; assetsDown: number };
  byStatus: { status: AssetStatus; count: number }[];
  byCriticality: { criticality: Criticality; count: number }[];
  byCategory: { categoryId?: string; name: string; color?: string; count: number }[];
  bySite: { siteId: string; name: string; count: number }[];
  /** For people who see several sites: the work at each (0.9.0). */
  bySiteWork?: { siteId: string; name: string; open: number; late: number; completedLast30: number; requestsWaiting: number }[];
  warrantyExpiring: { id: string; assetNumber: string; name: string; warrantyExpiresOn: string; warrantyType: WarrantyType }[];
  recentAssets: { id: string; assetNumber: string; name: string; status: AssetStatus; createdAt: string; siteName: string }[];
};

// ---------------- People & work ----------------
export type WorkType = 'Corrective' | 'Preventive' | 'Breakdown' | 'Inspection' | 'Predictive' | 'Project' | 'Safety' | 'Other';
export type WorkPriority = 'Low' | 'Medium' | 'High' | 'Urgent';
export type WorkOrderStatus = 'Open' | 'InProgress' | 'OnHold' | 'Completed' | 'Closed' | 'Cancelled';
export type HoldReason = 'WaitingForParts' | 'WaitingForApproval' | 'WaitingForAccess' | 'WaitingForContractor' | 'Other';
export type WorkRequestStatus = 'New' | 'Approved' | 'Rejected' | 'Cancelled' | 'Closed';
export const WORK_TYPES: WorkType[] = ['Corrective', 'Preventive', 'Breakdown', 'Inspection', 'Predictive', 'Project', 'Safety', 'Other'];
export const WORK_PRIORITIES: WorkPriority[] = ['Low', 'Medium', 'High', 'Urgent'];
export const WO_STATUSES: WorkOrderStatus[] = ['Open', 'InProgress', 'OnHold', 'Completed', 'Closed', 'Cancelled'];
export const HOLD_REASONS: HoldReason[] = ['WaitingForParts', 'WaitingForApproval', 'WaitingForAccess', 'WaitingForContractor', 'Other'];
export const WR_STATUSES: WorkRequestStatus[] = ['New', 'Approved', 'Closed', 'Rejected', 'Cancelled'];

export type Lookup = { id: string; code: string; name: string; color?: string; isActive: boolean; /** Availability types (0.19.0): Away or Extra. */ kind?: string;
  /** 0.28.0: the Arabic name (symptoms, causes, remedies, cancel reasons), raw as stored. */ nameAr?: string | null;
  /** 0.31.0: symptoms, causes and remedies only: a catch-all like "Other", which tells a supervisor nothing. */ isCatchAll?: boolean };
export type Employee = {
  id: string; code: string; fullName: string; jobTitle?: string; email?: string; phone?: string; tradeIds: string[]; siteIds: string[];
  hourlyRate?: number; overtimeRate?: number; isContractor: boolean; company?: string; userId?: string; notes?: string; isActive: boolean;
  /** The contractor company this person works for (0.17.0); their hours count as contractor cost. */
  companyId?: string; companyName?: string;
  openWorkOrders: number; rowVersion: string;
  /** When this person, who had left, was anonymised (0.25.0). */
  anonymisedAt?: string | null;
  /** Their own weekly working hours (0.9.0); none = their site's or the organization's. */
  workingHours?: WorkingDay[] | null;
};
export type EmployeeLookup = { id: string; code: string; fullName: string; tradeIds: string[]; isContractor: boolean; company?: string };
export type WorkOrderListItem = {
  id: string; number: string; title: string; type: WorkType; priority: WorkPriority; status: WorkOrderStatus; holdReason?: HoldReason;
  siteId: string; siteName: string; locationId?: string; locationPath?: string; assetId?: string; assetNumber?: string; assetName?: string;
  tradeName?: string; teamName?: string | null; cancelReasonName?: string | null; onlyWhenStopped?: boolean; assignees: string[]; dueDate?: string; createdAt: string; completedAt?: string; isOverdue: boolean;
  dueAt?: string | null; startBy?: string | null; respondedAt?: string | null; responseState: SlaState; completionState: SlaState;
  /** Its group (0.12.0). */
  groupId?: string | null; groupNumber?: string | null;
  /** Codes (0.14.0). */
  symptomName?: string | null; causeName?: string | null; remedyName?: string | null;
  /** Its code check (0.31.0); a reviewed row keeps the reasons it was flagged for. */
  codeCheckStatus?: CodeCheckStatus | null; codeCheckReasons?: CodeCheckReason[] | null;
  /** 0.42.0: where along a linear asset the job is, "7.250" or "3.100–3.400" (km, no unit), or null. */
  chainage?: string | null;
};
/** A work order's checklist step (0.13.0 adds its type, answer, photos and follow-up). */
export type WorkOrderStep = { id: string; sequence: number; description: string; /** 0.28.0 */ descriptionAr?: string | null; isDone: boolean; doneAt?: string; doneBy?: string; assetId?: string; reading?: string;
  remarks?: string; updatedAt?: string; updatedByName?: string; type: import('@/components/measure').StepType; unit?: string | null; decimals?: number | null;
  measurementPointId?: string | null; meterId?: string | null; meterName?: string | null; photoRequired: boolean; beforeStart: boolean; followUpKind: FollowUpKind; /** 0.40.0: the hazard this safety step came from. */ hazardId?: string | null;
  answer?: import('@/components/measure').StepAnswer | null; value?: number | null; textValue?: string | null; level?: import('@/components/measure').MeasureLevel | null;
  photos: { id: string; fileName: string; contentType: string }[]; followUp?: FollowUpLink | null };
export type WorkOrderDetail = {
  /** 0.28.0: the Arabic title and the safety notes (both languages), raw as stored. */ titleAr?: string | null; safetyNotes?: string | null; safetyNotesAr?: string | null;
  /** 0.20.0: its cost centre and the path "Production › Line 1". */
  costCentreId?: string | null; costCentrePath?: string | null;
  id: string; number: string; title: string; description?: string; type: WorkType; priority: WorkPriority; status: WorkOrderStatus; holdReason?: HoldReason;
  siteId: string; site: { id: string; name: string }; locationId?: string; locationTrail: { id: string; name: string }[];
  assetId?: string; asset?: { id: string; assetNumber: string; name: string; serialNumber?: string; status: AssetStatus; criticality: Criticality; notesToTechnician?: string; warrantyType: WarrantyType; warrantyExpiresOn?: string; underWarranty: boolean };
  requestedBy?: string; preventionNotes?: string;
  tradeId?: string; tradeName?: string; failureCodeId?: string; failureCode?: CodeRef | null;
  /** What was seen and what was done (0.14.0); the failure code is the cause. */
  symptomId?: string | null; symptom?: CodeRef | null; remedyId?: string | null; remedy?: CodeRef | null;
  teamId?: string | null; team?: { id: string; code: string; name: string; color?: string | null } | null;
  assignees: { employeeId: string; fullName: string; code: string; plannedHours?: number | null; hourlyRate?: number | null }[]; plannedStart?: string; dueDate?: string; estimatedHours?: number;
  startedAt?: string; completedAt?: string; closedAt?: string; completionNotes?: string; causeNotes?: string; assetWasDown: boolean; downtimeHours?: number;
  /** The asset stop this work order is about (completing it ends the stop), and whether the asset is down now. */
  downtime?: { id: string; startedAt: string; endedAt?: string | null; source: DowntimeSource; sourceNumber?: string | null } | null; assetDownSince?: string | null;
  locationNotesToTechnician?: string;
  request?: { id: string; number: string; requesterName?: string; status?: WorkRequestStatus; awaitingFeedback?: boolean; feedback?: RequestFeedback | null; comments?: RequestComment[] };
  /** 0.10.0 */
  accessWindows?: AccessWindow[]; onlyWhenStopped?: boolean; outsideWindows?: boolean; cancelReason?: { id: string; code: string; name: string } | null;
  pm?: { id: string; code: string; name: string }; pmDueDate?: string;
  /** Assets a PM round work order covers, in order (empty otherwise). */
  assets: { id: string; assetNumber: string; name: string }[];
  tasks: WorkOrderStep[];
  /** Smart checklists (0.13.0): the points its steps use, and the work order and step a follow-up came from. */
  points?: PointView[]; source?: StepSource | null;
  labor: { id: string; employeeId: string; employeeName: string; workDate: string; createdAt: string; hours: number; overtimeHours: number; rate: number; overtimeRate: number; notes?: string; cost: number; companyName?: string | null }[];
  /** 0.41.0: `toolCheckoutId` is set on a charge that came from returning a tool (it can't be edited or deleted here). */
  costs: { id: string; description: string; quantity: number; unitCost: number; vendor?: string; reference?: string; total: number; createdAt: string; toolCheckoutId?: string | null }[];
  parts: WoPartItem[];
  /** 0.42.0: the spot tapped on the map, and where along a linear asset the job is (km). */
  latitude?: number | null; longitude?: number | null; chainageFromKm?: number | null; chainageToKm?: number | null;
  plannedParts: PlannedPart[];
  /** Signatures captured on completion (attachments): shown on the page and printed on the job card. */
  signatures: { id: string; signedBy?: string | null; createdAt: string }[];
  /** Contractor (0.17.0): lines plus labour of company-linked employees (moved out of laborCost). */
  totals: { laborHours: number; laborCost: number; partsCost: number; otherCost: number; contractorHours: number; contractorCost: number; totalCost: number };
  planned: { laborHours: number; laborCost: number; partsCost: number; contractorHours: number; contractorCost: number; toolHours?: number; toolCost?: number; totalCost: number };
  contractors: ContractorLine[]; contractId?: string | null; contract?: { id: string; number: string; title: string; companyName: string } | null; coveredBy?: CoveredBy | null;
  dueAt?: string | null; dueFromTarget: boolean; startBy?: string | null; respondedAt?: string | null; sla: SlaView;
  /** 0.34.0: when the store keeper said the parts are set aside for it. */
  partsReadyAt?: string | null;
  allowedTransitions: WorkOrderStatus[]; isOverdue: boolean; createdAt: string; updatedAt?: string; legacyRef?: string; rowVersion: string;
  /** 0.12.0: the work template it was made from (documents shown, not copied), its own recipients, its group and the group's comments. */
  template?: { id: string; code: string; name: string; expectedStopHours?: number | null; documents: { id: string; fileName: string; contentType: string; size: number }[] } | null;
  recipients?: { id: string; fullName: string }[];
  group?: { id: string; number: string; title: string; comments: { id: string; body: string; userName?: string; createdAt: string }[] } | null;
  /** 0.31.0: its code check (null when it has none, or the check is off). */
  codeCheck?: CodeCheck | null;
  /** 0.40.0: the permit and lock gate as it stands now, and what is still open on its safety plan. */
  safety?: WorkOrderSafetySummary;
  /** 0.41.0: what the work needs (with where it comes from), who lacks it and the banner; empty when the organization has set nothing up. */
  qualifications?: import('@/lib/qualificationCheck').WorkOrderQualifications;
  /** 0.41.0: the tools planned for the job, out on it and back from it; null (no Tools tab) when the organization has no tool part and the job no tool line. */
  tools?: import('@/pages/work/tools').WorkOrderTools | null;
};
/** The code check of finished work (0.31.0): flagged by a rule, then confirmed or corrected by a supervisor. */
export type CodeCheckStatus = 'Flagged' | 'Confirmed' | 'Changed' | 'Cleared';
export type CodeCheckReason = 'Missing' | 'UnusualPair' | 'PassedOver' | 'CatchAll';
export type CodeCheckSource = 'Completion' | 'PastCheck' | 'Manual';
/** The past check (0.31.0): a count of the last 12 months' work that would be flagged, or the flagging itself. */
export type CodeCheckRun = {
  id: string; mode: 'Count' | 'Apply'; status: 'Queued' | 'Running' | 'Done' | 'Failed'; requestedByName: string; requestedAt: string;
  startedAt?: string | null; finishedAt?: string | null; total: number; counts: Partial<Record<CodeCheckReason, number>>; error?: string | null;
};
export type CodeCheck = { status: CodeCheckStatus; reasons: CodeCheckReason[]; source: CodeCheckSource; flaggedAt: string; reviewedAt?: string | null; reviewedByName?: string | null };
/** One of the last finished jobs on the same asset (0.31.0), its code names in the reader's language. */
export type LastJob = { id: string; number: string; title: string; completedAt: string; symptom: CodeRef | null; cause: CodeRef | null; remedy: CodeRef | null };
/** GET /work-orders/{id}/code-history (0.31.0): the codes of past work in tiers, and the last jobs on the asset. */
export type CodeHistory = import('@/components/codeSuggest').CodeHistoryTiers & { lastJobs: LastJob[] };
/** A part planned on a work order: what is still reserved for it and how short its store is (stock goes to the earliest due job first). */
export type PlannedPart = {
  id: string; partId: string; partNumber: string; partName: string; unitOfMeasure: string; storeId?: string | null; storeCode?: string | null;
  quantity: number; issued: number; reserved: number; short: number; unitCost: number; plannedCost: number; notes?: string | null;
  /** 0.28.0: partName is in the reader's language; purchase requests take this main name. */
  mainPartName?: string | null;
};
/** The 409 answer when a stock move would take stock reserved for other work. */
export type ReservedConflict = { title: string; reserved: { workOrderId: string; workOrderNumber: string; title?: string; moreShort: number }[] };
export type ActivityItem = { id: string; kind: 'comment' | 'status'; body?: string; from?: WorkOrderStatus; to?: WorkOrderStatus; holdReason?: HoldReason; by?: string; at: string };
export type WorkRequestListItem = {
  id: string; number: string; title: string; status: WorkRequestStatus; priority: WorkPriority; type: WorkType; siteId: string; siteName: string;
  locationName?: string; assetId?: string; assetNumber?: string; assetName?: string; requesterName?: string; requiredBy?: string; createdAt: string;
  workOrderId?: string; workOrderNumber?: string;
  respondBy?: string | null; dueAt?: string | null; responseState: SlaState; completionState: SlaState;
  requestTypeName?: string | null;
  symptomName?: string | null;
};
/** A symptom, cause or remedy as a record shows it (0.14.0). */
export type CodeRef = { id: string; code: string; name: string };
export type WorkRequestDetail = {
  symptomId?: string | null; symptom?: CodeRef | null;
  /** A request raised by a failed checklist step (0.13.0). */
  source?: StepSource | null;
  id: string; number: string; title: string; description?: string; status: WorkRequestStatus; priority: WorkPriority; type: WorkType;
  siteId: string; site: { id: string; name: string }; locationId?: string; locationName?: string; assetId?: string; asset?: { id: string; assetNumber: string; name: string };
  requesterName?: string; requesterEmail?: string; requesterPhone?: string; requiredBy?: string; decisionNote?: string; decidedAt?: string; decidedBy?: string;
  workOrder?: { id: string; number: string; status: WorkOrderStatus; dueDate?: string | null; dueAt?: string | null }; createdAt: string; createdBy?: string; canCancel: boolean; downtimeEventId?: string | null;
  respondBy?: string | null; dueAt?: string | null; dueFromTarget: boolean; sla: SlaView;
  /** 0.10.0 */
  requestTypeId?: string | null; requestType?: { id: string; name: string; defaultTradeId?: string | null } | null; extraRecipients: { id: string; name: string }[];
  accessWindows: AccessWindow[]; onlyWhenStopped: boolean; awaitingFeedback: boolean; canAnswer: boolean; feedback: RequestFeedback[];
  /** The active service contract covering its asset (0.17.0). */
  coveredBy?: CoveredBy | null;
  /** 0.42.0: the spot tapped on the map, and where along a linear asset the problem is (km). */
  latitude?: number | null; longitude?: number | null; chainageFromKm?: number | null; chainageToKm?: number | null;
};
export type WorkDashboard = {
  open: number; overdue: number; completedLast30: number; /** The organization's date the last 30 days start from (0.29.1). */ completedFrom?: string; requestsAwaiting: number; late: number; dueSoon: number; responseLate: number;
  byStatus: { status: WorkOrderStatus; count: number }[]; byPriority: { priority: WorkPriority; count: number }[];
  urgent: { id: string; number: string; title: string; priority: WorkPriority; status: WorkOrderStatus; dueDate?: string; assetNumber?: string }[];
};
export type AssetOpenWork = {
  status: AssetStatus; warrantyType: WarrantyType; warrantyExpiresOn?: string; underWarranty: boolean;
  openWorkOrders: { id: string; number: string; title: string; status: WorkOrderStatus; priority: WorkPriority }[];
  openRequests: { id: string; number: string; title: string }[];
};

// ---------------- Preventive maintenance ----------------
export type PmScheduleType = 'FixedInterval' | 'DayOfWeekInMonth' | 'DateOfMonth' | 'Meter' | 'Calendar';
export type PmBasis = 'Scheduled' | 'Actual';
export type FrequencyUnit = 'Day' | 'Week' | 'Month' | 'Year';
export type MeterTrigger = 'Incremental' | 'Threshold';
export type DayName = 'Sunday' | 'Monday' | 'Tuesday' | 'Wednesday' | 'Thursday' | 'Friday' | 'Saturday';
export const PM_TYPES: PmScheduleType[] = ['FixedInterval', 'DayOfWeekInMonth', 'DateOfMonth', 'Meter', 'Calendar'];
export const FREQ_UNITS: FrequencyUnit[] = ['Day', 'Week', 'Month', 'Year'];
export const DAY_NAMES: DayName[] = ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday'];

export type PmTaskListItem = { id: string; code: string; name: string; tradeId?: string; estimatedHours?: number; isActive: boolean; stepCount: number; scheduleCount: number };
export type PmTaskPart = { partId: string; partNumber: string; partName: string; unitOfMeasure: string; quantity: number; unitCost: number };
// ---------------- Smart checklists (0.13.0) ----------------
export const STEP_TYPES = ['Check', 'Number', 'Meter', 'Text'] as const;
export type { StepType, StepAnswer, MeasureLevel } from '@/components/measure';
export const FOLLOW_UP_KINDS = ['Default', 'None', 'WorkOrder', 'Request'] as const;
export type FollowUpKind = (typeof FOLLOW_UP_KINDS)[number];
export const MEASUREMENT_KINDS = ['Temperature', 'Pressure', 'Current', 'Voltage', 'Level', 'Consumption', 'Other'] as const;
export type MeasurementKind = (typeof MEASUREMENT_KINDS)[number];
/** A template step's definition. */
export type StepDetail = { description: string; /** 0.28.0 */ descriptionAr?: string | null; type: import('@/components/measure').StepType; unit?: string | null; decimals?: number | null;
  measurementPointId?: string | null; photoRequired: boolean; beforeStart: boolean; followUp: FollowUpKind; followUpTemplateId?: string | null };
export type PointLevels = { validMin?: number | null; validMax?: number | null; alarmLow?: number | null; alertLow?: number | null; target?: number | null;
  alertHigh?: number | null; alarmHigh?: number | null };
export type MeasurementPointItem = PointLevels & { id: string; code: string; name: string; kind: MeasurementKind; unit?: string | null; decimals: number; isActive: boolean;
  assetCount: number; readingCount: number };
export type MeasurementPointDetail = PointLevels & { id: string; code: string; name: string; kind: MeasurementKind; unit?: string | null; decimals: number; isActive: boolean;
  alarmLowTemplateId?: string | null; alertLowTemplateId?: string | null; alertHighTemplateId?: string | null; alarmHighTemplateId?: string | null;
  assets: { id: string; assetNumber: string; name: string; siteId: string }[]; usedBy: { id: string; code: string; name: string }[]; rowVersion: string };
export type PointView = PointLevels & { id: string; code: string; name: string; kind: MeasurementKind; unit?: string | null; decimals: number };
export type MeasurementReadingItem = { id: string; value: number; readAt: string; level: import('@/components/measure').MeasureLevel; assetId?: string | null;
  assetNumber?: string | null; workOrderId?: string | null; workOrderNumber?: string | null; followUpWorkOrderId?: string | null; followUpRequestId?: string | null;
  followUpNumber?: string | null; note?: string | null; byName?: string | null };
export type AssetMeasurement = PointView & { isActive: boolean; readings: { id: string; readAt: string; value: number; level: import('@/components/measure').MeasureLevel;
  workOrderId?: string | null; followUpWorkOrderId?: string | null; followUpRequestId?: string | null; byName?: string | null; note?: string | null }[] };
export type FollowUpLink = { kind: 'workOrder' | 'request'; id: string; number: string };
export type StepSource = { workOrderId: string; number: string; title: string; stepSequence?: number | null; stepDescription?: string | null;
  answer?: import('@/components/measure').StepAnswer | null; value?: number | null; unit?: string | null; level?: import('@/components/measure').MeasureLevel | null;
  textValue?: string | null; remarks?: string | null; photos: { id: string; fileName: string; contentType: string }[] };

/** A tool a template needs (0.41.0): its planned hours, and the charge and cost the server worked out. */
export type PmTaskTool = { partId: string; partNumber: string; partName: string; quantity: number; plannedHours: number | null; rate: number; plannedCost: number };
export type PmTaskDetail = { id: string; code: string; name: string; /** 0.28.0 */ nameAr?: string | null; titleAr?: string | null; safetyNotesAr?: string | null; description?: string; tradeId?: string; estimatedHours?: number; safetyNotes?: string; isActive: boolean; steps: string[];
  stepDetails: StepDetail[];
  parts: PmTaskPart[]; partsCost: number; rowVersion: string;
  /** 0.41.0: the qualifications the work asks for, and the tools it needs with their planned cost. */
  qualificationIds?: string[]; tools?: PmTaskTool[]; toolsCost?: number;
  /** Work template fields (0.12.0). */
  title?: string | null; workType: WorkType; priority?: WorkPriority | null; recipientIds: string[]; expectedStopHours?: number | null;
  usedBy: { schedules: { id: string; code: string; name: string; role: 'routine' | 'everyNth' | 'lower' | 'upper' | 'asset' }[];
    checklists: { id: string; assetId?: string | null; assetCategoryId?: string | null; name?: string | null }[]; openWorkOrders: number } };
/** Estimated cost of one PM visit: parts at current average cost plus estimated hours at the technicians' average rate. */
export type VisitCost = { parts: number; labour: number; total: number };
export type PmScheduleListItem = {
  id: string; code: string; name: string; type: PmScheduleType; basis: PmBasis; isActive: boolean; siteId: string; siteName: string; assetId?: string; assetNumber?: string;
  assetName?: string; locationName?: string; taskCode: string; taskName: string; schedule: string; nextDueDate?: string; nextDueReading?: number; meterUnit?: string;
  meterReading?: number; lastGeneratedAt?: string; lastWorkOrderId?: string; lastWorkOrderNumber?: string; openWorkOrders: number; isOverdue: boolean; multipleTasks: number;
  /** Number of assets a round covers; 0 for single-asset/location schedules. */
  assetCount: number;
  onlyWhenStopped?: boolean;
};
export type PmScheduleDetail = {
  /** 0.41.0: give each work order the team's members as its technicians. */
  addTeamMembers?: boolean;
  /** 0.28.0: the Arabic name, raw as stored. */ nameAr?: string | null;
  onlyWhenStopped?: boolean; costCentreId?: string | null;
  /** 0.21.0: aimed at an asset group, and the members it would cover today. */
  assetGroupId?: string | null; groupAssets?: { id: string; assetNumber: string; name: string }[];
  /** The service contract it is done under (0.17.0). */
  contractId?: string | null;
  id: string; code: string; name: string; description?: string; siteId: string; locationId?: string; assetId?: string; asset?: { id: string; assetNumber: string; name: string };
  /** A round's assets in order (empty for single-asset/location schedules). */
  assets: { id: string; assetNumber: string; name: string; pmTaskId?: string | null }[];
  tradeId?: string; teamId?: string | null; priority: WorkPriority; assigneeIds: string[]; pmTaskId: string; task: { id: string; code: string; name: string };
  extraTasks: { pmTaskId: string; everyNth: number }[]; type: PmScheduleType; basis: PmBasis; frequency: number; unit: FrequencyUnit;
  weekOfMonth?: number; dayOfWeek?: DayName; dayOfMonth?: number; workPeriodDays: number; wholeMonth: boolean; leadDays: number; startDate: string;
  nextDueDate?: string; lastDueDate?: string; lastGeneratedAt?: string; generationCount: number; meterId?: string;
  meter?: { id: string; code: string; name: string; unit: string; currentReading?: number }; meterTrigger?: MeterTrigger; meterInterval?: number;
  nextDueReading?: number; lowerLimit?: number; upperLimit?: number; lowerTaskId?: string; upperTaskId?: string; timeBased: boolean; isActive: boolean;
  schedule: string; upcoming: string[]; recentWorkOrders: { id: string; number: string; title: string; status: WorkOrderStatus; pmDueDate?: string; completedAt?: string }[];
  visitCost: VisitCost; legacyRef?: string; rowVersion: string;
  /** 0.12.0 */
  recipientIds: string[]; skipStatusesOverride?: AssetStatus[] | null; nonWorkingDaysOverride?: DayName[] | null; noStackingOverride?: boolean | null;
  multiAssetMode: MultiAssetMode; groupPlan: GroupPlan; spreadParts?: number | null; calendarIds: string[]; calendars: { id: string; code: string; name: string }[];
  extraMeters: { meterId: string; code: string; name: string; unit: string; currentReading?: number | null; interval: number; nextDueReading?: number | null }[];
};
export type MultiAssetMode = 'Round' | 'Group';
export type GroupPlan = 'Copy' | 'Split';
export type CalendarKind = 'Interval' | 'Dates';
export type ScheduleCalendarItem = { id: string; code: string; name: string; kind: CalendarKind; frequency: number; unit: FrequencyUnit; anchorDate?: string | null;
  dateCount: number; isActive: boolean; scheduleCount: number; next?: string | null };
export type ScheduleCalendarDetail = Omit<ScheduleCalendarItem, 'next'> & { dates: string[]; next: string[]; usedBy: { id: string; code: string; name: string }[]; rowVersion: string };
export type OccurrenceList = {
  dates: { date: string; dueDate: string; templateName?: string; status: 'Planned' | 'Generated'; workOrderId?: string; workOrderNumber?: string; workOrderStatus?: WorkOrderStatus;
    groupId?: string; groupNumber?: string }[];
  readings: { reading: number; estimatedDate?: string | null }[];
};
export type WorkGroupStatus = 'Open' | 'InProgress' | 'Completed' | 'Closed' | 'Cancelled';
export type WorkGroupListItem = { id: string; number: string; title: string; siteId: string; siteName: string; pmScheduleId?: string; pmCode?: string; dueDate?: string;
  plannedStart?: string; status: WorkGroupStatus; total: number; done: number };
export type WorkGroupDetail = {
  id: string; number: string; title: string; siteId: string; siteName: string; pmDueDate?: string; plannedStart?: string; dueDate?: string; dueAt?: string; createdAt: string;
  pm?: { id: string; code: string; name: string } | null; status: WorkGroupStatus;
  children: { id: string; number: string; title: string; status: WorkOrderStatus; assetId?: string; assetNumber?: string; assetName?: string; dueDate?: string; completedAt?: string;
    assignees: { employeeId: string; fullName: string }[]; stepsDone: number; stepsTotal: number; laborHours: number; cost: number }[];
  totals: { laborHours: number; laborCost: number; partsCost: number; otherCost: number; contractorCost?: number; totalCost: number };
  comments: { id: string; body: string; userName?: string; createdAt: string }[];
};
export type PmRunResult = { scheduleId: string; code: string; name: string; dueDate?: string; taskName?: string; assetNumber?: string; workOrderId?: string; workOrderNumber?: string; skipped?: string; groupId?: string; groupNumber?: string };
export type ForecastItem = { date: string; id: string; code: string; name: string; assetNumber?: string; siteName: string; type: PmScheduleType; taskName: string; overdue: boolean;
  /** The schedule's next occurrence: generating it creates no other work order. */
  isNext: boolean;
  /** Estimated cost of the visit. */
  cost: number };
export type MeterItem = { id: string; code: string; name: string; assetId: string; assetNumber: string; assetName: string; unit: string; currentReading?: number; lastReadAt?: string; maxDailyIncrement?: number; isActive: boolean; schedules: number;
  /** Meter propagation (0.12.0): the meter this one follows, and how many follow it. */
  sourceMeterId?: string | null; sourceCode?: string | null; followers?: number };
export type MeterReadingItem = { id: string; value: number; readAt: string; note?: string; source: string; byName?: string; workOrderId?: string };

// ---------------- Inventory ----------------
export type StockTransactionType = 'Receipt' | 'Issue' | 'Return' | 'Adjustment' | 'TransferOut' | 'TransferIn' | 'KitOut' | 'KitIn';
export type StoreItem = { id: string; code: string; name: string; siteId: string; siteName: string; description?: string; isActive: boolean; parts: number; stockValue: number;
  /** 0.34.0: the bin parts for jobs are set aside in (null = none). */ stagingBin?: string | null };
export type PartListItem = {
  id: string; partNumber: string; name: string; manufacturer?: string; unitOfMeasure: string; groupName?: string; averageCost: number; isCritical: boolean; isShelfItem: boolean;
  isActive: boolean; onHand: number; reserved: number; available: number; onOrder: number; low: boolean; value: number;
  /** 0.24.0: its stock is serial units. */
  isSerialTracked?: boolean;
  /** 0.41.0: a serial part that is a tool (checked out and returned, never fitted). */
  isTool?: boolean;
  /** 0.34.0: its ABC class in the chosen store (only when a store is chosen). */
  abcClass?: AbcClass | null;
};
/** 0.34.0 */
export type AbcClass = 'A' | 'B' | 'C';
/** 0.34.0: one week of the cycle view (its first day, and how many lines of each class fall due). */
export type WeekLoad = { weekStart: string; a: number; b: number; c: number };
/** 0.34.0: one store on the Cycle counts tab. */
export type CycleStoreView = {
  storeId: string; code: string; name: string; dueToday: number; overdue: number; dailyLines: number; nextWeeks: WeekLoad[];
  summary: { a: number; b: number; c: number; valueA: number; valueB: number; valueC: number }; openCycleCountId: string | null;
};
export type PartLookup = { id: string; partNumber: string; name: string; /** 0.28.0: name is in the reader's language; purchasing lines take this main name. */ mainName?: string | null; unitOfMeasure: string; averageCost: number; lastPurchasePrice?: number; isShelfItem: boolean; preferredSupplierId?: string; onHand: number;
  /** How many the asset's spare-parts list says (only when looked up for an asset). */
  onAsset?: number | null };
export type StockLevelItem = { id: string; storeId: string; storeCode: string; storeName: string; bin?: string; minLevel: number; reorderLevel: number; maxLevel: number; reorderQuantity: number; quantityOnHand: number;
  /** Reserved for open work orders' planned parts; available = on hand − reserved (may be negative). */
  reserved: number; available: number;
  /** 0.34.0: the ABC class, the value it was ranked on, whether it was set by hand, and the count dates. */
  abcClass?: AbcClass | null; abcValue?: number | null; abcPinned?: boolean; nextCountOn?: string | null; lastCountedOn?: string | null };
export type PartDetail = {
  /** 0.28.0: the Arabic name, raw as stored. */ nameAr?: string | null;
  id: string; partNumber: string; name: string; specification?: string; manufacturer?: string; manufacturerPartNumber?: string; unitOfMeasure: string; groupId?: string; groupName?: string;
  standardPrice: number; averageCost: number; lastPurchasePrice?: number; leadTimeDays?: number; isCritical: boolean; isShelfItem: boolean; allowNegativeStock: boolean;
  preferredSupplierId?: string; preferredSupplier?: { id: string; code: string; name: string }; barcode?: string; alternatePartIds: string[];
  alternates: { id: string; partNumber: string; name: string }[]; notes?: string; isActive: boolean; levels: StockLevelItem[];
  batches: { storeId: string; batchNumber: string; quantity: number; expiry?: string }[]; onHand: number; reserved: number; available: number; onOrder: number; stockValue: number;
  /** Open work orders holding this part, in the order stock goes to them (earliest due first). */
  reservedFor: { workOrderId: string; workOrderNumber: string; title?: string; storeCode: string; reserved: number; short: number; dueDate?: string }[];
  /** Assets whose spare-parts list has this part. */
  usedOn: { assetId: string; assetNumber: string; assetName: string; quantity: number; note?: string | null }[];
  legacyRef?: string; rowVersion: string;
  /** 0.24.0: each piece is a unit with a serial number; its life in months gives each unit's end of life. */
  isSerialTracked?: boolean; unitLifeMonths?: number | null;
  /** 0.41.0: a serial part that is a tool (checked out and returned), and its hourly charge. */
  isTool?: boolean; toolRate?: number | null;
  /** 0.34.0: stock on a shipment still on the road, per receiving store. */
  inTransit?: { toStoreId: string; code?: string | null; quantity: number }[];
};
export type StockTransactionItem = {
  id: string; type: StockTransactionType; date: string; partId: string; partNumber: string; partName: string; unit: string; storeId: string; storeCode: string;
  quantity: number; unitCost: number; total: number; workOrderId?: string; workOrderNumber?: string; purchaseOrderId?: string; reference?: string; batchNumber?: string;
  expiryDate?: string; notes?: string; createdByName?: string; createdAt: string;
  /** 0.20.0: parts issued to (or returned from) a location without a work order carry their own cost centre. */
  locationId?: string | null; costCentreId?: string | null;
};
export type ProposalItem = {
  partId: string; partNumber: string; partName: string; unitOfMeasure: string; isCritical: boolean; storeId: string; storeCode: string; siteId: string; quantityOnHand: number;
  reserved: number; available: number; onOrder: number; minLevel: number; reorderLevel: number; maxLevel: number; suggestedQuantity: number; preferredSupplierId?: string; supplierName?: string; unitPrice: number; belowMinimum: boolean;
  /** The part's catalogue suppliers (0.18.0), preferred first. */
  catalogue?: CatalogueOption[];
};
export type CatalogueOption = { supplierId: string; supplierName: string; packName: string; packSize: number; packPrice?: number | null; currency: string; minPacks: number; discountPercent: number; isPreferred: boolean };
export type WoPartItem = { id: string; type: StockTransactionType; date: string; partId: string; partNumber: string; partName: string; unitOfMeasure: string; storeId: string; storeCode: string; quantity: number; unitCost: number; total: number; batchNumber?: string; notes?: string; createdByName?: string };

// ---------------- Purchasing ----------------
export type PurchaseOrderStatus = 'Draft' | 'Submitted' | 'Approved' | 'PartiallyReceived' | 'Received' | 'Closed' | 'Cancelled';
export const PO_STATUSES: PurchaseOrderStatus[] = ['Draft', 'Submitted', 'Approved', 'PartiallyReceived', 'Received', 'Closed', 'Cancelled'];
export type SupplierItem = { id: string; code: string; name: string; contactName?: string; email?: string; phone?: string; city?: string; country?: string; currency?: string; paymentTerms?: string; isSupplier: boolean; isContractor: boolean; isManufacturer: boolean; isActive: boolean; openOrders: number; receivedYtd: number };
export type SupplierContact = { id?: string; name: string; role?: string | null; phone?: string | null; email?: string | null };
export type SupplierAddress = { id?: string; label?: string | null; address: string; city?: string | null; country?: string | null };
export type SupplierRate = { categoryId: string; rate: number; categoryName?: string };
export type SupplierDetail = { id: string; code: string; name: string; contactName?: string; email?: string; phone?: string; address?: string; city?: string; country?: string; taxNumber?: string; paymentTerms?: string; currency?: string;
  isSupplier: boolean; isContractor: boolean; isManufacturer: boolean; notes?: string; isActive: boolean; contacts: SupplierContact[]; addresses: SupplierAddress[]; rates: SupplierRate[] };
/** Picker rows (0.17.0: by role; contractor pickers use the contacts and rates). */
export type SupplierLookup = { id: string; code: string; name: string; currency?: string; paymentTerms?: string; contacts: { id: string; name: string; role?: string }[]; rates: { categoryId: string; rate: number }[] };
/** A kind of contractor work with a default hourly rate (0.17.0). */
export type ContractorCategory = { id: string; code: string; name: string; defaultRate: number; isActive: boolean };
export type PoListItem = { id: string; number: string; status: PurchaseOrderStatus; orderTypeName?: string | null; orderDate: string; expectedDate?: string; supplierId: string; supplierName: string; siteName: string; currency: string; requestedBy?: string; lines: number; total: number; receivedPercent: number; isOverdue: boolean };
export type PoLine = {
  id: string; lineNumber: number; partId?: string; partNumber?: string; isShelfItem: boolean; description: string; unitOfMeasure?: string; quantity: number; unitPrice: number; discountPercent: number;
  netUnitPrice: number; lineTotal: number; quantityReceived: number; outstanding: number; storeId?: string; storeCode?: string; workOrderId?: string; workOrderNumber?: string; accountCode?: string;
  purchaseRequestLineId?: string | null; request?: { id: string; number: string } | null;
  /** 0.18.0: pieces per ordered unit and the supplier's part number. */
  packSize: number; supplierPartNumber?: string | null; partUnit?: string | null;
  /** 0.24.0: a serial part's line asks a serial per piece at receipt; a repair line names the unit under repair. */
  isSerialTracked?: boolean; unitId?: string | null; unitSerial?: string | null; unitAssetNumber?: string | null;
};
export type PoDetail = {
  id: string; number: string; status: PurchaseOrderStatus; siteId: string; siteName: string; supplierId: string;
  supplier: { id: string; code: string; name: string; contactName?: string; email?: string; phone?: string; address?: string; city?: string; country?: string; taxNumber?: string };
  orderDate: string; expectedDate?: string; requestedBy?: string; currency: string; exchangeRate: number; paymentTerms?: string; shippingMethod?: string; deliverTo?: string; supplierQuoteRef?: string;
  taxPercent: number; shippingCost: number; notes?: string; submittedAt?: string; approvedAt?: string; approvedByName?: string; cancelledAt?: string; cancelReason?: string; createdAt: string; legacyRef?: string;
  lines: PoLine[]; totals: { subtotal: number; tax: number; shippingCost: number; total: number; totalInBase: number };
  receipts: { id: string; date: string; purchaseOrderLineId?: string; partNumber: string; storeCode: string; quantity: number; unitCost: number; reference?: string; batchNumber?: string; createdByName?: string }[];
  isOverdue: boolean; actions: { edit: boolean; submit: boolean; approve: boolean; approvalLimitExceeded: boolean; reject: boolean; receive: boolean; close: boolean; cancel: boolean; delete: boolean; restartApproval?: boolean };
  orderTypeId?: string | null; orderType?: { id: string; code: string; name: string } | null;
  approval?: import('@/pages/purchasing/approvals').ApprovalPanel | null;
  rowVersion: string;
};

// ---------------- Reports ----------------
export type ReportParam = { name: string; type: 'dateRange' | 'site' | 'select' | 'number' | 'asset' | 'year' | 'bool' | 'costCentre' | 'assetGroup' | 'category' | 'trade'; options?: { value: string; label: string }[]; default?: string | number };
export type ReportDef = { key: string; category: string; title: string; description: string; permission: string; params: ReportParam[] };
export type ReportColumnType = 'text' | 'number' | 'currency' | 'percent' | 'date' | 'datetime' | 'hours' | 'plan';
export type ReportResult = {
  key: string; title: string; subtitle?: string; columns: { key: string; label: string; type: ReportColumnType }[]; rows: Record<string, unknown>[];
  chart?: { type: 'bar' | 'line' | 'donut'; x: string; series: string[]; stacked: boolean }; summary: ReportKpi[];
};
/** A report's summary figure; listQuery (0.31.0) is the work order list's query that opens the work it counts. */
export type ReportKpi = { label: string; value: number | null; type: ReportColumnType; listQuery?: string | null };

// ---- Settings › Import ----
export type ImportOutcome = 'New' | 'Changed' | 'Unchanged' | 'Problem';
export type FieldChange = { column: string; old: string | null; new: string | null };
export type RowResult = { row: number; key: string; outcome: ImportOutcome; changes: FieldChange[]; problems: string[] };
/** One sheet of a check or import; `rows` lists the new, changed and problem rows (not the unchanged ones). */
export type SheetResult = { sheet: string; new: number; changed: number; unchanged: number; problems: number; rows: RowResult[]; ignoredColumns: string[] };
export type ImportResult = { saved: boolean; sheets: SheetResult[]; newLookups: string[]; notes: string[]; stopped: string | null };
/** A check or import running in the background (0.26.0). `result` comes with one job, not in the history list. */
/** A 4CSQL import CWorks ran into this organization (0.29.7), as `/import/legacy` lists it; only a first slice of the warnings comes with it. */
export type LegacyComparisonRow = { key: string; source: number; cmx: number; matches: boolean };
/** A kind whose removals a sync held back, and why (0.45.0). */
export type LegacyHeld = { kind: string; wouldRemove: number; reason: 'skipped' | 'empty' | 'tooMany' | 'inUse' };
export type LegacyImport = {
  id: string; kind: 'Import' | 'Sync'; status: 'Done' | 'Failed' | 'Stopped'; startedBy: string; startedAt: string; finishedAt: string | null;
  counts: Record<string, { created: number; updated: number; removed?: number }>; warnings: string[]; warningCount: number;
  /** A sync's report (0.45.0): 4CSQL's count next to CMX's for twelve keys, the parts whose stock differs, and what was removed and held back. */
  comparison: LegacyComparisonRow[]; stockDiffCount: number; removed: number; held: LegacyHeld[];
};
/** `GET /import/legacy` (0.45.0): shadow is null unless the organization is in shadow sync. */
export type LegacyImportsAnswer = { shadow: { since: string; lastCopyAt: string | null } | null; jobs: LegacyImport[] };
export type ImportJob = {
  id: string; save: boolean; status: 'Queued' | 'Running' | 'Done' | 'Failed'; fileName: string; userName?: string | null;
  createdAt: string; startedAt?: string | null; finishedAt?: string | null; sheet?: string | null; rowsDone: number; rowsTotal: number;
  waitingBehind: number; error?: string | null; result?: ImportResult | null;
};

/** Service contracts (0.17.0). */
export type ContractStatus = 'Upcoming' | 'Active' | 'Expired' | 'Terminated';
export type ExpectedPer = 'Year' | 'Quarter' | 'Month';
export type ContractListItem = { id: string; number: string; title: string; companyName: string; typeName?: string; siteName?: string; startDate: string; endDate: string;
  status: ContractStatus; value?: number; currency?: string; deadline?: string; needsAttention: boolean; autoRenew: boolean };
export type ContractDetail = {
  id: string; number: string; title: string; status: ContractStatus; deadline?: string | null; needsAttention: boolean;
  supplierId: string; company: { id: string; code: string; name: string; contactName?: string; phone?: string; email?: string };
  managerId?: string | null; manager?: { id: string; name: string } | null; contractTypeId?: string | null; type?: { id: string; code: string; name: string } | null;
  tradeId?: string | null; trade?: { id: string; code: string; name: string } | null; siteId?: string | null; site?: { id: string; code: string; name: string } | null;
  notes?: string | null; startDate: string; endDate: string; value?: number | null; currency?: string | null; paymentTerms?: string | null;
  expectedWorkOrders?: number | null; expectedPer?: ExpectedPer | null; autoRenew: boolean; renewalMonths?: number | null; noticeDays: number; alertDays: number;
  terminatedOn?: string | null; terminationReason?: string | null;
  periods: { id: string; number: number; startDate: string; endDate: string; value?: number | null; isRenewal: boolean }[];
  amendments: { id: string; date: string; description: string; newValue?: number | null; createdAt: string; createdByName?: string }[];
  assets: { assetId: string; assetNumber: string; name: string; siteName: string; yearlyCost?: number | null }[];
  workOrders: { id: string; number: string; title: string; status: WorkOrderStatus; completedAt?: string | null; dueDate?: string | null }[]; workOrderCount: number;
  actions: { edit: boolean; amend: boolean; terminate: boolean; delete: boolean }; rowVersion: string;
};
export type ContractOption = { id: string; number: string; title: string; companyName: string; status: ContractStatus; covers: boolean };
export type CoveredBy = { id: string; number: string; title: string; companyName: string };
export type ContractorLine = { id: string; supplierId: string; companyName: string; categoryId?: string | null; categoryName?: string | null; contactId?: string | null; personName?: string | null;
  plannedHours: number; hoursDone: number; doneOn?: string | null; rate: number; cost: number; plannedCost: number; notes?: string | null;
  /** The planned visit day (0.19.0); none = the work order's day. */
  plannedOn?: string | null };

/** A type of time away or extra time (0.19.0). */
export type AvailabilityType = { id: string; code: string; name: string; color?: string | null; kind: 'Away' | 'Extra'; isActive: boolean };
/** Time away or extra time for a person or a team (0.19.0). */
export type AvailabilityEntry = {
  id: string; typeId: string; typeName: string; typeColor?: string | null; typeKind: 'Away' | 'Extra'; employeeId?: string | null; employeeName?: string | null;
  teamId?: string | null; teamName?: string | null; from: string; to: string; days: string[]; hours?: number | null; notes?: string | null;
};

/** A part's supplier with their pack and price (0.18.0). */
export type SupplierPartRow = {
  id: string; supplierId: string; supplierCode: string; supplierName: string; supplierActive: boolean; supplierPartNumber?: string | null; packName: string; packSize: number;
  packPrice?: number | null; currency: string; discountPercent: number; leadTimeDays?: number | null; minPacks: number; notes?: string | null; isActive: boolean; isPreferred: boolean;
  lastPaidPrice?: number | null; lastPaidDiscount?: number | null; lastPaidCurrency?: string | null; lastPaidOn?: string | null;
};
/** An order line as the catalogue fills it (0.18.0). */
export type FilledLine = { partId: string; unitOfMeasure: string; packSize: number; quantity: number; unitPrice: number; discountPercent: number; supplierPartNumber?: string | null; leadTimeDays?: number | null; cataloguePrice: boolean };

/** 0.20.0: a cost centre in the tree; `path` is "Production › Line 1" with hidden parents' names included. */
export type CostCentre = { id: string; code: string; name: string; parentId?: string | null; siteId?: string | null; siteName?: string | null; isActive: boolean; path: string };
export type BudgetRow = { costCentreId: string; path: string; isActive: boolean; months: number[]; total: number };
export type BudgetYear = { year: number; rows: BudgetRow[] };

/** 0.21.0: brands with their models, units, and asset groups. */
export type BrandItem = { id: string; name: string; isActive: boolean; models: { id: string; name: string; isActive: boolean }[] };
export type UnitItem = { id: string; symbol: string; name: string; nameAr?: string | null; isActive: boolean };
export type AssetGroupItem = { id: string; code: string; name: string; siteId?: string | null; siteName?: string | null; isActive: boolean; memberCount: number };
export type AssetGroupDetail = { id: string; code: string; name: string; siteId?: string | null; isActive: boolean; members: { id: string; assetNumber: string; name: string; siteId: string }[] };

// ---------------- Serial units (0.24.0) ----------------
export type UnitState = 'InStore' | 'Fitted' | 'AtRepair' | 'Scrapped';
/** A unit: an asset linked to its serial-tracked part, in a store, fitted to an asset, at repair or scrapped. */
export type UnitRow = {
  id: string; assetNumber: string; serialNumber?: string | null; partId: string; partNumber?: string | null; partName?: string | null; state: UnitState;
  storeId?: string | null; storeName?: string | null; fittedToId?: string | null; fittedToNumber?: string | null; fittedToName?: string | null;
  siteId: string; siteName?: string | null; endOfLifeOn?: string | null; repairCount: number; repairCost: number;
  /** 0.34.0: New, Refurbished or Used; a unit with none reads New. */ condition?: 'New' | 'Refurbished' | 'Used';
};
/** The units list answers at most 500 rows; capped says more matched (0.26.1). */
export type UnitList = { items: UnitRow[]; capped: boolean };
export type UnitMovementKind = 'Received' | 'Registered' | 'Fitted' | 'Removed' | 'SentForRepair' | 'BackFromRepair' | 'Scrapped' | 'Transferred' | 'ConditionChanged';
export type UnitOutcome = 'Store' | 'Repair' | 'Scrap';
export type UnitMovement = {
  kind: UnitMovementKind; at: string; storeId?: string | null; storeName?: string | null; assetId?: string | null; assetNumber?: string | null; assetName?: string | null;
  workOrderId?: string | null; workOrderNumber?: string | null; purchaseOrderId?: string | null; purchaseOrderNumber?: string | null;
  outcome?: UnitOutcome | null; note?: string | null; cost?: number | null; byName?: string | null;
};
/** 0.41.0: isTool is true for a unit of a tool part: its card shows its checkouts. */
export type UnitDetail = UnitRow & { movements: UnitMovement[]; isTool?: boolean };
/** A work order's units: fitted to its asset(s). */
export type WoUnit = { id: string; assetNumber: string; serialNumber?: string | null; partId: string; partNumber?: string | null; partName?: string | null; fittedToId: string; since?: string | null };
/** An asset's units now and before. */
export type FittedUnits = {
  now: { unitId: string; assetNumber: string; serialNumber?: string | null; partName?: string | null; since?: string | null }[];
  before: { unitId: string; assetNumber: string; serialNumber?: string | null; partName?: string | null; from?: string | null; to: string; outcome?: UnitOutcome | null }[];
};

/** Settings › Security (0.25.0): the organization's password rules, one session per person and how long the activity log keeps changes. */
export interface SecuritySettings {
  passwordMinLength: number;
  /** 0 = passwords don't expire. */
  passwordExpiryDays: number;
  /** How many recent passwords can't be used again (0 = only the current one). */
  passwordHistory: number;
  oneSessionPerUser: boolean;
  /** null = keep every change. */
  activityRetentionMonths: number | null;
}

/** Who must use two-step sign-in (0.30.0): group names, and how many people that asks and how many already use it. */
export interface TwoStepRule { requireFor: string[]; asked: number; already: number }

/** Allowed networks for office users (0.30.0): the saved ranges, whether API keys obey them, and the address CMX sees for this request (null when it can't tell). */
export interface NetworksRule { ranges: string[]; coverApiKeys: boolean; yourAddress: string | null }

/** E-mail people about a sign-in from a new device or country (0.30.0). */
export interface AlertsRule { on: boolean }

/** One activity log entry (0.25.0). `changes` is the stored JSON of changed fields; masked values read "••••". */
export type ActivityRow = {
  id: string; timestamp: string; userId?: string | null; userName?: string | null; source: 'Web' | 'Phone' | 'Import' | 'API' | 'Job'; changeId: string;
  entityType: string; entityId: string; parentType?: string | null; parentId?: string | null; recordLabel: string; action: string; changes?: string | null;
};

/** Settings › Storage (0.25.0). */
export type StorageOverview = {
  totalBytes: number; files: number; deletedBytes: number;
  byKind: { kind: 'Images' | 'Videos' | 'Documents' | 'Signatures' | 'Other'; bytes: number; files: number }[];
  byRecord: { entityType: string; bytes: number; files: number }[];
};
export type StorageFile = {
  id: string; fileName: string; contentType: string; size: number; entityType: string; entityId: string; kind: string;
  recordLabel?: string | null; uploadedBy?: string | null; uploadedAt: string;
};

/** What anonymising a person would do (0.25.0); `blocked` says why it can't be done yet. */
export type AnonymisePreview = { placeholder: string; confirmWith: string; records: number; sameNameAs: string[]; blocked: string | null };

/** An API key (0.26.0); the key itself is only ever in the answer that made it. */
export type ApiKeyStatus = 'Active' | 'Expired' | 'Revoked' | 'AccountInactive';
export type ApiKeyRow = {
  id: string; name: string; serviceAccountId: string; serviceAccountName?: string | null; prefix: string; readOnly: boolean; createdAt: string;
  createdByName?: string | null; expiresAt?: string | null; lastUsedAt?: string | null; revokedAt?: string | null; status: ApiKeyStatus;
};

/** The PM review (0.39.0): what the list suggests for a PM; the server writes these names. */
export type ReviewSuggestionName = 'None' | 'GetDone' | 'Shorten' | 'Lengthen' | 'TooNew';
export type PmReviewCounts = { getDone: number; shorten: number; lengthen: number; none: number; tooNew: number };
export type PmReviewRow = {
  scheduleId: string; code: string; name: string; siteName: string; templateName: string | null; assetsCovered: number; frequency: number; unit: FrequencyUnit;
  suggestedFrequency: number | null; suggestedUnit: FrequencyUnit | null; suggestion: ReviewSuggestionName;
  /** On-time visits out of every visit that fell due, 0 to 1; null when none did. */
  compliance: number | null; completedVisits: number; findings: number; linkedBreakdowns: number;
  /** Already worded for the reader, in the person's language. */
  reasons: string[]; rowVersion: string;
};
export type PmReviewResponse = { counts: PmReviewCounts; total: number; rows: PmReviewRow[] };
export type PmReviewApplyInput = { frequency: number; unit: FrequencyUnit; rowVersion: string };

/** Permits to work, lock-out and hazards (0.40.0): the server writes these names. */
export const ENERGY_TYPES = ['Electrical', 'Mechanical', 'Hydraulic', 'Pneumatic', 'Chemical', 'Thermal', 'Gravity', 'Process', 'Radiation', 'Other'] as const;
export const LOCK_TYPES = ['Padlock', 'BreakerLock', 'ValveLock', 'PlugLock', 'BlindFlange', 'Other'] as const;
export const VERIFY_METHODS = ['TryStart', 'VoltageTest', 'PressureGauge', 'BleedPoint', 'Visual', 'Other'] as const;
export const PERMIT_STATUSES = ['Requested', 'Approved', 'Issued', 'Suspended', 'Closed', 'Cancelled'] as const;
export const PERMIT_ANSWERS = ['Yes', 'No', 'NotApplicable'] as const;
export const PERMIT_SIGNATURE_ROLES = ['Issuer', 'Receiver', 'Extra', 'HandBack', 'CloseIssuer'] as const;
export type EnergyType = (typeof ENERGY_TYPES)[number];
export type LockType = (typeof LOCK_TYPES)[number];
export type VerifyMethod = (typeof VERIFY_METHODS)[number];
export type PermitStatus = (typeof PERMIT_STATUSES)[number];
export type PermitAnswer = (typeof PERMIT_ANSWERS)[number];
export type PermitSignatureRole = (typeof PERMIT_SIGNATURE_ROLES)[number];

/** A gas reading a permit type asks for; a limit left out is not checked. */
export type GasReading = { name: string; nameAr: string | null; unit: string; min: number | null; max: number | null };
export type PermitQuestion = { text: string; textAr: string | null };
export type PermitRole = { name: string; nameAr: string | null };

export type Hazard = {
  id: string; code: string; name: string; nameAr: string | null; precautions: string | null; precautionsAr: string | null; isActive: boolean; rowVersion: string;
};
export type PermitTypeRow = {
  id: string; code: string; name: string; nameAr: string | null; gasTestRequired: boolean; gasReadings: GasReading[]; maxValidityHours: number; needsApproval: boolean;
  questions: PermitQuestion[]; extraSignatures: PermitRole[]; isActive: boolean; sequence: number; rowVersion: string;
  /** 0.41.0 */ qualificationIds?: string[];
};
export type IsolationPointRow = {
  id: string; siteId: string; siteName: string | null; assetId: string | null; assetName: string | null; locationId: string | null; locationName: string | null; code: string;
  where: string; whereAr: string | null; energyType: EnergyType; lockType: LockType; verifyMethod: VerifyMethod; verifyNotes: string | null; verifyNotesAr: string | null;
  fromAi: boolean; isActive: boolean; rowVersion: string;
};
/** What "Add the standard list" added. */
export type StandardListResult = { hazardsAdded: number; permitTypesAdded: number };

/** An item of a template's, an asset's or a work order's safety plan, named in the reader's language. */
export type PlanItem = {
  id: string; sequence: number; kind: 'hazard' | 'permitType' | 'isolationPoint'; hazardId: string | null; permitTypeId: string | null; isolationPointId: string | null;
  code: string; name: string; isActive: boolean; fromAi: boolean; addedByName: string | null; onAnotherSite: boolean; usedBy: string[];
};
/** An item to put on a plan: exactly one id. */
export type PlanItemInput = { hazardId?: string | null; permitTypeId?: string | null; isolationPointId?: string | null; fromAi: boolean };

/** What the AI suggests for a plan: nothing is saved until a person ticks rows. */
export type SafetySuggestion = {
  hazards: { id: string; code: string; name: string; reason: string }[];
  permitTypes: { id: string; code: string; name: string; reason: string }[];
  points: { id: string; code: string; where: string; reason: string }[];
  newPoints: { where: string; energyType: EnergyType; lockType: LockType; verifyMethod: VerifyMethod; reason: string }[];
};

/** A work order's permit and lock gate (0.40.0): the reasons are already worded for the reader. */
export type WorkOrderSafetySummary = { gate: { reasons: string[]; completeReasons: string[] }; openItems: number; siteLocked: boolean };
/** A permit as the work order's Safety tab lists it under its permit type. */
export type SafetyPermit = { id: string; permitTypeId: string; number: string; status: PermitStatus; issuedAt: string | null; validTo: string | null; holderName: string };
export type SafetyRequirement = { id: string; permitTypeId: string; code: string | null; name: string | null; source: string; permits: SafetyPermit[] };
/** An isolation row of a work order and its lock's current cycle. */
export type SafetyIsolation = {
  id: string; isolationPointId: string; sequence: number; source: string; code: string; where: string; energyType: EnergyType; lockType: LockType; verifyMethod: VerifyMethod;
  lockNumber: string | null; appliedAt: string | null; appliedByName: string | null; verifiedAt: string | null; verifiedByName: string | null;
  removedAt: string | null; removedByName: string | null; signedOffAt: string | null; signedOffByName: string | null; sharedWith: string[]; rowVersion: string;
};
export type SafetyHazard = { stepId: string; hazardId: string; sequence: number; code: string | null; name: string | null; description: string; answered: boolean };
/** GET /work-orders/{id}/safety: the Safety tab. */
export type WorkOrderSafety = { hazards: SafetyHazard[]; requirements: SafetyRequirement[]; isolations: SafetyIsolation[]; planHasMore: boolean; gate: WorkOrderSafetySummary['gate'] };

/** A row of the permit list (GET /permits). */
export type PermitRow = {
  id: string; number: string; status: PermitStatus; permitTypeId: string; typeCode: string; typeName: string; workOrderId: string; workOrderNumber: string; workOrderTitle: string;
  siteId: string; siteName: string; holderName: string; requestedAt: string; issuedAt: string | null; validTo: string | null; timesSuspended: number;
};
/** A reading of a gas test with the limits it was held to. */
export type GasValue = { name: string; unit: string; min: number | null; max: number | null; value: number };
export type PermitAnswerItem = { text: string; textAr: string | null; answer: PermitAnswer };
export type PermitGasTest = { id: string; takenAt: string; takenByName: string; instrument: string | null; readings: GasValue[]; passed: boolean };
export type PermitSignature = { id: string; round: number; role: PermitSignatureRole; roleName: string | null; signedByName: string; signedAt: string; attachmentId: string | null };
export type PermitHistory = {
  requestedAt: string; requestedByName: string; approvedAt: string | null; approvedByName: string | null; issuedAt: string | null; issuedByName: string | null; firstIssuedAt: string | null;
  validTo: string | null; suspendedAt: string | null; suspendedByName: string | null; suspendReason: string | null; closedAt: string | null; closedByName: string | null; closeNote: string | null;
  cancelledAt: string | null; cancelledByName: string | null; cancelReason: string | null; timesSuspended: number; timesExpired: number;
};
/** GET /permits/{id}: the permit, its type, history, gas tests and signatures, and the moves the reader may make. */
export type PermitDetail = {
  id: string; number: string; status: PermitStatus; description: string | null; round: number; rowVersion: string; type: PermitTypeRow;
  workOrder: { id: string; number: string; title: string; status: WorkOrderStatus }; site: { id: string; name: string }; area: { id: string; name: string } | null; asset: { id: string; name: string } | null;
  holder: { employeeId: string | null; companyId: string | null; companyName: string | null; name: string; phone: string | null }; history: PermitHistory;
  gasTests: PermitGasTest[]; signatures: PermitSignature[]; answers: PermitAnswerItem[];
  canApprove: boolean; canIssue: boolean; canSuspend: boolean; canClose: boolean; canCancel: boolean;
  /** 0.41.0: the type lists qualifications, and the holder is a contractor company whose own are not kept in CMX (the server says so in `contractorNote`). */
  needsQualifications?: boolean; contractorNote?: string | null;
};

/** GET /permits/board: the live permits by site and area. `endsInMinutes` is negative once an Issued permit is past its end: read `expired` first. */
export type BoardConflict = { permitId: string; number: string; pointCode: string };
export type BoardPermit = {
  id: string; number: string; typeName: string; status: PermitStatus; expired: boolean; workOrderId: string; workOrderNumber: string; assetName: string | null; holderName: string;
  holderCompany: string | null; validTo: string | null; endsInMinutes: number | null; locksOn: number; locksTotal: number; conflicts: BoardConflict[];
};
export type BoardArea = { locationId: string | null; name: string; permits: BoardPermit[] };
export type BoardSite = { siteId: string; siteName: string; areas: BoardArea[] };
export type PermitBoardView = { sites: BoardSite[] };
