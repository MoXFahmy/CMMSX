namespace FourC.Cmms.Migration;

/// <summary>Why a mirror sync holds back the removal of records it can't see in 4CSQL (<see cref="MirrorGuard.Decide"/>).</summary>
public enum MirrorHold
{
    /// <summary>The removals may run.</summary>
    None,
    /// <summary>The 4CSQL table of the kind was skipped; it is never removed, not even with apply removals.</summary>
    Skipped,
    /// <summary>4CSQL returned no rows at all for a kind that holds records in CMX.</summary>
    Empty,
    /// <summary>More than 10 % of the CMX records (and more than 20) would go.</summary>
    TooMany,
    /// <summary>
    /// A live record of the organization still points to it through a foreign key (R10), so it is kept, even with apply removals. The Remove
    /// stage sets these aside before the guard; <see cref="MirrorGuard.Decide"/> never returns it.
    /// </summary>
    InUse,
}

/// <summary>
/// The removal guard of a 4CSQL mirror sync (D7). A glitch in the source must never remove data: an empty or sharply smaller source holds the
/// removals back unless the operator applies them for this sync only, and a skipped table is never removed.
/// </summary>
public static class MirrorGuard
{
    /// <summary>
    /// Decides whether the <paramref name="removals"/> of one kind may run, given the counts of CMX and 4CSQL. Nothing to remove is
    /// <see cref="MirrorHold.None"/>. A skipped table holds in every case. Otherwise, apply removals lets everything through, then an empty
    /// source holds, then more than 10 % (and more than 20) holds. The 10 % test is exact integer arithmetic.
    /// </summary>
    public static MirrorHold Decide(int cmxCount, int sourceCount, int removals, bool sourceSkipped, bool applyRemovals)
    {
        if (removals == 0) return MirrorHold.None;
        if (sourceSkipped) return MirrorHold.Skipped;
        if (applyRemovals) return MirrorHold.None;
        if (sourceCount == 0 && cmxCount > 0) return MirrorHold.Empty;
        if ((long)removals * 10 > cmxCount && removals > 20) return MirrorHold.TooMany;
        return MirrorHold.None;
    }
}
