using FourC.Cmms.Core.Assets;
using FourC.Cmms.Core.Common;
using FourC.Cmms.Core.Locations;

namespace FourC.Cmms.Core.Tenancy;

public class Tenant : Entity
{
    public required string Name { get; set; }
    /// <summary>URL-safe unique identifier (e.g. "acme-foods").</summary>
    public required string Slug { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public TenantSettings Settings { get; set; } = new();
    /// <summary>0.29.0: set when the organization signed itself up and its owner has not yet used the e-mailed link; null for every other organization.</summary>
    public DateTimeOffset? SignUpPendingSince { get; set; }
    /// <summary>SHA-256 (hex) of the link's token; the token itself is only ever in the e-mail.</summary>
    public string? SignUpTokenHash { get; set; }
    public DateTimeOffset? SignUpTokenExpires { get; set; }

    /// <summary>0.29.4: the kind of plan. Organizations from before it are Paid.</summary>
    public PlanKind Kind { get; set; } = PlanKind.Paid;
    /// <summary>Office users the plan includes; null = no limit.</summary>
    public int? OfficeUserLimit { get; set; }
    /// <summary>Technicians the plan includes; null = no limit.</summary>
    public int? TechnicianLimit { get; set; }
    public DateOnly? StartsOn { get; set; }
    /// <summary>The first day the organization is read-only (the subscription's "Ends on"); null = no end.</summary>
    public DateOnly? EndsOn { get; set; }
    public string? PlanNotes { get; set; }
    public SubscriptionState State { get; set; } = SubscriptionState.Active;
    public DateTimeOffset? StateChangedAt { get; set; }
    /// <summary>An operator suspended it by hand; a new Ends on doesn't reactivate it.</summary>
    public bool SuspendedManually { get; set; }
    public DateOnly? SuspendedOn { get; set; }
    /// <summary>The last reminder threshold (30, 14 or 7 days) e-mailed for the current Ends on.</summary>
    public int? ReminderSent { get; set; }

    /// <summary>0.29.7: set while CWorks moves the organization's data from 4CSQL (it can look around, nothing can be changed); null otherwise.</summary>
    public DateTimeOffset? SetupSince { get; set; }
    /// <summary>0.45.0: set while the organization's data is copied from the live 4CSQL every night (look-only, like the setup stage); null otherwise.</summary>
    public DateTimeOffset? ShadowSince { get; set; }
    /// <summary>0.45.0: a practice copy for training: it sends no e-mail and no push.</summary>
    public bool Practice { get; set; }
    /// <summary>When the organization went live after its setup; null if it never had a setup stage.</summary>
    public DateTimeOffset? WentLiveAt { get; set; }
    /// <summary>0.30.0: the first day of the month whose automatic export was last made; null = never.</summary>
    public DateOnly? LastMonthlyExportFor { get; set; }
}

/// <summary>0.30.0: who must sign in with a code from an authenticator app (combine the groups).</summary>
[Flags]
public enum TwoStepGroups { None = 0, Administrators = 1, Approvers = 2, Buyers = 4, Everyone = 8 }

/// <summary>Per-tenant configuration stored as JSON. Replaces the legacy keyvalue / relable / tblFeatures tables.</summary>
/// <summary>
/// The organization's security rules (0.25.0). Saved on their own (Settings › Security): the organization settings page keeps
/// them as they are, so a page from before 0.25.0 can't reset them. The defaults change nothing.
/// </summary>
public class SecuritySettings
{
    /// <summary>8–64.</summary>
    public int PasswordMinLength { get; set; } = 8;
    /// <summary>0 = never; otherwise 30–730 days after a password was set.</summary>
    public int PasswordExpiryDays { get; set; }
    /// <summary>A new password can't be one of the last N (0 = no check, up to 24).</summary>
    public int PasswordHistory { get; set; }
    /// <summary>Signing in on another device asks whether to end the other session.</summary>
    public bool OneSessionPerUser { get; set; }
    /// <summary>Activity older than this many months is deleted nightly; null = keep everything (12–120 otherwise).</summary>
    public int? ActivityRetentionMonths { get; set; }
    /// <summary>0.30.0: who must use two-step sign-in; None = nobody is made to.</summary>
    public TwoStepGroups RequireTwoStepFor { get; set; }
    /// <summary>0.30.0: addresses or ranges (CIDR) office users may sign in from; empty = anywhere.</summary>
    public List<string> AllowedNetworks { get; set; } = [];
    /// <summary>The allowed networks also apply to API keys.</summary>
    public bool NetworksCoverApiKeys { get; set; }
    /// <summary>Minutes without use before a sign-in ends; null = the default (720).</summary>
    public int? IdleMinutes { get; set; }
    /// <summary>Hours a sign-in may last in all; null = no maximum.</summary>
    public int? MaxSessionHours { get; set; }
    /// <summary>E-mail people about sign-ins from a new device or country.</summary>
    public bool SignInAlerts { get; set; }
    /// <summary>The due date of the access review a reminder was last e-mailed for.</summary>
    public DateOnly? AccessReviewReminderSentFor { get; set; }
}

/// <summary>0.34.0: how an organization counts and values its stock.</summary>
public sealed class InventorySettings
{
    public bool CycleCounting { get; set; }
    public DateOnly? CycleCountingSince { get; set; }
    /// <summary>The share of stock value (percent) that makes up class A, then class B; the rest is class C.</summary>
    public int AbcShareA { get; set; } = 80;
    public int AbcShareB { get; set; } = 15;
    /// <summary>Days between counts of a part, by class.</summary>
    public int IntervalA { get; set; } = 30;
    public int IntervalB { get; set; } = 90;
    public int IntervalC { get; set; } = 365;
    /// <summary>Store id → lines a day; a store not listed keeps up with the intervals.</summary>
    public Dictionary<Guid, int> DailyLines { get; set; } = [];
    /// <summary>Serial units carry a condition, and refurbished and used units are valued at a share of their cost.</summary>
    public bool TrackUnitCondition { get; set; }
    public int RefurbishedRate { get; set; } = 80;
    public int UsedRate { get; set; } = 50;
}

/// <summary>0.37.0: how asset health is weighed and how the criticality matrix levels an assessed asset.</summary>
public sealed class HealthSettings
{
    /// <summary>Weights 0-10 of age, PM, breakdowns, readings, backlog, downtime, cost and steps, in that order.</summary>
    public int[] Weights { get; set; } = [3, 2, 3, 2, 1, 2, 1, 1];
    /// <summary>25 levels, index = (likelihood - 1) * 5 + (consequence - 1).</summary>
    public List<Criticality> Matrix { get; set; } = CriticalityMatrix.BuildDefault();
    /// <summary>Maintenance cost to replacement cost (percent) above which an asset is flagged.</summary>
    public int MrrFlagPercent { get; set; } = 30;
}

/// <summary>0.38.0: how recommended stock levels are worked out, and whether a change to levels needs approval.</summary>
public sealed class StockSettings
{
    /// <summary>Fewer counted months than this gives no recommendation (NotEnoughHistory). Fixed, so not a saved setting.</summary>
    public const int MinHistoryMonths = 3;
    /// <summary>Received orders needed before the measured lead time is used. Fixed, so not a saved setting.</summary>
    public const int LeadTimeSamplesNeeded = 3;

    /// <summary>The share of order cycles with no stock-out (percent), by the part's class.</summary>
    public Dictionary<Criticality, decimal> ServiceLevels { get; set; } = new()
    {
        [Criticality.Low] = 90m,
        [Criticality.Medium] = 95m,
        [Criticality.High] = 97.5m,
        [Criticality.Critical] = 99m,
    };
    /// <summary>Months of use the levels are worked out on.</summary>
    public int HistoryMonths { get; set; } = 12;
    /// <summary>The lead time of a part with no measured, catalogue or part lead time.</summary>
    public int DefaultLeadTimeDays { get; set; } = 30;
    /// <summary>Days of use one order covers when no ordering cost is set.</summary>
    public int OrderCoverDays { get; set; } = 90;
    /// <summary>The cost of placing one order; null leaves the economic order quantity off.</summary>
    public decimal? OrderingCost { get; set; }
    /// <summary>The yearly cost of holding stock, as a percent of its value.</summary>
    public int HoldingRatePercent { get; set; } = 20;
    /// <summary>Days with no use after which a part is slow-moving, then obsolete.</summary>
    public int SlowMovingDays { get; set; } = 180;
    public int ObsoleteDays { get; set; } = 730;
    /// <summary>The least a covered critical spare is held at.</summary>
    public int CriticalSpareMinimum { get; set; } = 1;
    /// <summary>The class of a part that is not critical and is listed on no asset.</summary>
    public Criticality UnlinkedClass { get; set; } = Criticality.Medium;
    /// <summary>A proposed change to levels waits for someone with the approval permission; off, it is applied at once.</summary>
    public bool NeedsApproval { get; set; } = true;
}

/// <summary>0.42.0: the organization's map switch (the server also needs a map style) and phone check-ins.</summary>
public class MapsSettings
{
    /// <summary>Shows the map, positions on assets and locations, and linear assets. Off for organizations that existed before 0.42.0.</summary>
    public bool On { get; set; }
    /// <summary>A technician can check in at a job; only the distance from the job is kept.</summary>
    public bool CheckIn { get; set; }
    /// <summary>How near the job counts as there (50 to 2,000 m).</summary>
    public int CheckInRadiusM { get; set; } = 200;
}

public class TenantSettings
{
    /// <summary>0.42.0: the map switch and check-ins.</summary>
    public MapsSettings Maps { get; set; } = new();
    /// <summary>0.37.0: health weights, the criticality matrix and the replace-or-repair flag.</summary>
    public HealthSettings Health { get; set; } = new();
    /// <summary>0.38.0: stock-level optimisation (service levels, history, lead time, ordering and approval).</summary>
    public StockSettings Stock { get; set; } = new();
    /// <summary>0.34.0: cycle counting, ABC classes and unit condition.</summary>
    public InventorySettings Inventory { get; set; } = new();
    /// <summary>0.34.0: the prefix of transfer shipments.</summary>
    public string ShipmentNumberPrefix { get; set; } = "TR-";

    /// <summary>0.30.0: a full export of the organization is made and kept 7 days on the 1st of each month.</summary>
    public bool MonthlyExport { get; set; }

    /// <summary>0.25.0: password rules, one session per person and activity retention.</summary>
    public SecuritySettings Security { get; set; } = new();

    public Terminology Terminology { get; set; } = new();
    /// <summary>The same terms shown in Arabic.</summary>
    public Terminology TerminologyArabic { get; set; } = Terminology.Arabic();
    /// <summary>0.21.0: the organization's names, colours, order and hidden values, by list (workType, priority, assetStatus, criticality) then value.</summary>
    public Dictionary<string, Dictionary<string, ListLabel>> ListLabels { get; set; } = new();
    /// <summary>Language for people who haven't chosen one, and for e-mails to suppliers ("en" or "ar").</summary>
    public string DefaultLanguage { get; set; } = "en";
    public string AssetNumberPrefix { get; set; } = "AST-";
    public int AssetNumberPadding { get; set; } = 5;
    public bool AutoNumberAssets { get; set; } = true;
    public string WorkOrderNumberPrefix { get; set; } = "WO-";
    public string WorkRequestNumberPrefix { get; set; } = "WR-";
    /// <summary>0.21.0: numbers (not assets') restart each year with the year in them: WO-2027-00001.</summary>
    public bool RestartNumbersYearly { get; set; }
    /// <summary>Require "action taken" notes before a work order can be completed.</summary>
    public bool RequireCompletionNotes { get; set; } = true;
    /// <summary>Completing a work order needs at least one labour entry.</summary>
    public bool RequireLaborToComplete { get; set; }
    /// <summary>Completing a work order needs every checklist step ticked (none to tick passes).</summary>
    public bool RequireAllTasksDone { get; set; }
    /// <summary>Completing a work order needs every Number, Meter and Text step answered (0.13.0).</summary>
    public bool RequireReadingSteps { get; set; }
    /// <summary>What a failed checklist step raises when the step says "Default" (0.13.0).</summary>
    public FourC.Cmms.Core.Pm.FollowUpKind FollowUpDefault { get; set; } = FourC.Cmms.Core.Pm.FollowUpKind.Request;
    /// <summary>The work template for follow-up work orders when the default is a work order.</summary>
    public Guid? FollowUpTemplateId { get; set; }
    /// <summary>The organization's logo (0.14.0): when it was last uploaded (Unix ms), or null when there is none. Pages add it to the logo's address.</summary>
    public long? LogoVersion { get; set; }
    /// <summary>The logo's media type (image/png, image/jpeg or image/webp), from its first bytes.</summary>
    public string? LogoContentType { get; set; }
    /// <summary>The AI assistant (0.15.0) is on for this organization; it also needs the server's key.</summary>
    public bool AiEnabled { get; set; }
    /// <summary>AI actions a month; empty = the server's ceiling. Never above the ceiling.</summary>
    public int? AiMonthlyLimit { get; set; }
    /// <summary>Nameplate readings a month (0.32.0); empty = the server's readings ceiling, 0 = off. Never above the ceiling. A pool of its own, apart from <see cref="AiMonthlyLimit"/>.</summary>
    public int? AiNameplateLimit { get; set; }
    /// <summary>AI manual readings a month (0.39.0); empty = the server's manuals ceiling, 0 = off. Never above the ceiling. A pool of its own, apart from <see cref="AiMonthlyLimit"/>.</summary>
    public int? AiManualLimit { get; set; }
    /// <summary>The organization's mains frequency in Hz (0.32.0): 50 or 60. Fills the 50 Hz / 60 Hz columns of a nameplate. Missing in older settings = 50.</summary>
    public int MainsFrequency { get; set; } = 50;
    /// <summary>Completing breakdown work needs a failure code (a cause).</summary>
    public bool RequireFailureCodeForBreakdowns { get; set; }
    /// <summary>Which codes completing work needs (0.31.0). Null = derived from <see cref="RequireFailureCodeForBreakdowns"/>; saving it keeps that flag in step.</summary>
    public RequiredCodesSetting? RequiredCodes { get; set; }
    /// <summary>The code check (0.31.0): flag doubtful codes at completion. On for every organization unless switched off.</summary>
    public bool CodeCheckEnabled { get; set; } = true;
    /// <summary>Logging labour or ticking a checklist step on an Open work order moves it to In progress.</summary>
    public bool AutoStartWork { get; set; }
    /// <summary>Generate PM work orders automatically when they come within each schedule's lead time.</summary>
    public bool AutoGeneratePm { get; set; } = true;
    public string PurchaseOrderNumberPrefix { get; set; } = "PO-";
    public string PurchaseRequestNumberPrefix { get; set; } = "PR-";
    /// <summary>Users told about new purchase requests (0.16.0); empty = everyone who may approve requests at the site.</summary>
    public List<Guid> PurchaseRequestRecipientIds { get; set; } = [];
    /// <summary>Users told when a contract needs attention, besides its manager (0.17.0); with no manager either, everyone who may manage contracts.</summary>
    public List<Guid> ContractAlertRecipientIds { get; set; } = [];
    /// <summary>Default sales tax / VAT applied to new purchase orders.</summary>
    public decimal DefaultTaxPercent { get; set; }
    public string Currency { get; set; } = "USD";
    public string DateFormat { get; set; } = "yyyy-MM-dd";
    public string TimeZone { get; set; } = "UTC";

    /// <summary>Send e-mail notifications at all (off until an administrator switches it on).</summary>
    public bool EmailEnabled { get; set; }
    /// <summary>E-mail events (keys from <c>EmailEvents</c>) the organization switched off.</summary>
    public List<string> DisabledEmails { get; set; } = [];
    /// <summary>Who gets each e-mail: event key → recipient kinds (<c>EmailRecipientKinds</c>). An event not listed uses its defaults.</summary>
    public Dictionary<string, List<string>> EmailRecipients { get; set; } = [];
    /// <summary>Actions that need a comment (<c>CommentActions</c>); completing follows <see cref="RequireCompletionNotes"/>.</summary>
    public List<string> CommentRequiredFor { get; set; } = ["reject", "refuse"];

    /// <summary>PM generation skips occurrences of single-asset schedules (and drops round assets) whose asset has one of these statuses.</summary>
    public List<AssetStatus> PmSkipAssetStatuses { get; set; } = [];
    /// <summary>PM work landing on these weekdays starts on the next working day; the schedule keeps its own dates.</summary>
    public List<DayOfWeek> PmNonWorkingDays { get; set; } = [];
    /// <summary>Scheduled-basis PM occurrences are skipped while an earlier work order of the same schedule is still open.</summary>
    public bool PmNoStacking { get; set; }

    /// <summary>Response and completion targets per priority (none until someone sets them); see <c>Sla</c>.</summary>
    public List<Work.SlaTarget> SlaTargets { get; set; } = [];
    /// <summary>Hours a technician can work in a day, for the planning board's load per person.</summary>
    public decimal DailyCapacityHours { get; set; } = 8;
    /// <summary>The organization's weekly working hours; empty = every day from 08:00 for <see cref="DailyCapacityHours"/> (before 0.9.0).</summary>
    public List<People.WorkingDay> WorkingHours { get; set; } = [];
}

/// <summary>Customers rename hierarchy levels (e.g. legacy "Department" shown as "Site").</summary>
public class Terminology
{
    public string Site { get; set; } = "Site";
    public string Sites { get; set; } = "Sites";
    public string Location { get; set; } = "Location";
    public string Locations { get; set; } = "Locations";
    public string Asset { get; set; } = "Asset";
    public string Assets { get; set; } = "Assets";

    /// <summary>The Arabic defaults (with the article, as they read in labels and sentences).</summary>
    public static Terminology Arabic() => new() { Site = "الموقع", Sites = "المواقع", Location = "المكان", Locations = "الأماكن", Asset = "الأصل", Assets = "الأصول" };
}

/// <summary>The codes completing work must carry (0.31.0): each of symptom, cause and remedy, for these work types, and for any work that stopped its asset.</summary>
public sealed class RequiredCodesSetting
{
    public bool Symptom { get; set; }
    public bool Cause { get; set; }
    public bool Remedy { get; set; }
    public List<FourC.Cmms.Core.Work.WorkType> WorkTypes { get; set; } = [];
    /// <summary>Also for work of any type that the asset was down for.</summary>
    public bool WhenAssetWasDown { get; set; }
}
