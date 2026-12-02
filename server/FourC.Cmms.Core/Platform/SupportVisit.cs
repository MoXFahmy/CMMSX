using FourC.Cmms.Core.Common;

namespace FourC.Cmms.Core.Platform;

/// <summary>
/// One CWorks support visit into a client organization (0.30.1): who went in (an operator of the client console), when, and how it ended.
/// The client's own activity log carries the matching start and end lines; this row is what the banner and the visit history read.
/// </summary>
public class SupportVisit : Entity, ITenantOwned
{
    public Guid TenantId { get; set; }
    public Guid OperatorId { get; set; }
    /// <summary>The operator's name as it was when the visit started (it stays as written if the operator is renamed later).</summary>
    public required string OperatorName { get; set; }
    /// <summary>The console session the visit was opened from; ending that session ends the visit.</summary>
    public Guid OperatorSessionId { get; set; }
    /// <summary>The client-side session (<see cref="Identity.UserSession"/>) the visit works through, once it is made.</summary>
    public Guid? UserSessionId { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    /// <summary>One of <see cref="SupportVisitEnds"/>; null while the visit is open.</summary>
    public string? EndedHow { get; set; }
    /// <summary>Why the operator went in (optional, at most 200 characters); shown to the client.</summary>
    public string? Reason { get; set; }
    /// <summary>The language the operator chose inside this visit (0.30.2); null means the organization's default. It lives on the visit, not on the shared support account.</summary>
    public string? Language { get; set; }
}

/// <summary>How a support visit ended; stored as text in <see cref="SupportVisit.EndedHow"/>.</summary>
public static class SupportVisitEnds
{
    public const string Left = nameof(Left);
    public const string ConsoleSignedOut = nameof(ConsoleSignedOut);
    public const string ConsoleSessionEnded = nameof(ConsoleSessionEnded);
    public const string OperatorChanged = nameof(OperatorChanged);
    public const string OpenedAnother = nameof(OpenedAnother);
    public const string Network = nameof(Network);
    public const string ClientUnavailable = nameof(ClientUnavailable);
    /// <summary>The console's Open client saved the visit but its client sign-in did not finish (an error, or the console tab closed).</summary>
    public const string OpenFailed = nameof(OpenFailed);
}
