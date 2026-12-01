using FourC.Cmms.Core.Data;
using FourC.Cmms.Core.Tenancy;

namespace FourC.Cmms.Api.Infrastructure;

/// <summary>
/// An organization's session rules (0.30.0, design §6.7): how long a browser sign-in may go unused (<see cref="Idle"/>) and how long it may
/// last in all (<see cref="Max"/>). Null means today's behaviour. The Android app is exempt (<see cref="Sessions.IsAndroidApp"/>).
/// </summary>
public sealed record SessionLimits(TimeSpan? Idle, TimeSpan? Max)
{
    /// <summary>Only these are accepted (minutes of no use).</summary>
    public static readonly int[] IdleChoices = [15, 30, 60, 120, 240, 480, 720];

    /// <summary>Only these are accepted (hours from sign-in).</summary>
    public static readonly int[] MaxChoices = [8, 12, 24, 72, 168, 720];

    public static readonly SessionLimits None = new(null, null);

    public static SessionLimits Of(SecuritySettings s) =>
        new(s.IdleMinutes is { } i ? TimeSpan.FromMinutes(i) : null, s.MaxSessionHours is { } h ? TimeSpan.FromHours(h) : null);

    public static async Task<SessionLimits> OfAsync(CmmsDbContext db, Guid tenantId, CancellationToken ct) => Of(await PasswordRules.SettingsAsync(db, tenantId, ct));
}
