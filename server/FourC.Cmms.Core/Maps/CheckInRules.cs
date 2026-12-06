namespace FourC.Cmms.Core.Maps;

/// <summary>0.42.0: the pure rules of a technician's check-in at a job (C12, C13). Only a distance is kept, never a position.</summary>
public static class CheckInRules
{
    public const int RadiusMin = 50, RadiusMax = 2000;

    public const string Off = "Check-in is off for your organization.";
    public const string NoPosition = "This job has no position, so a check-in can't show where you were. Ask your planner to add the asset's position.";
    public const string RadiusRange = "Check-in distance must be between 50 and 2,000 m.";

    /// <summary>Near the job: the distance less the phone's own uncertainty is within the radius.</summary>
    public static bool Near(int distanceM, int accuracyM, int radiusM) => distanceM - accuracyM <= radiusM;

    /// <summary>A second check-in on the same job by the same person within 5 minutes (either side) is answered "done" with no new row.</summary>
    public static bool Repeat(DateTimeOffset previous, DateTimeOffset at) => (at - previous).Duration() < TimeSpan.FromMinutes(5);
}
