namespace FourC.Cmms.Api.Infrastructure;

/// <summary>The release number this server runs (the VERSION file, stamped into the assembly at build time): what /api/health reports as <c>release</c>.</summary>
public static class AppRelease
{
    public static readonly string Number = (typeof(AppRelease).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
        .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "0.0.0-dev").Split('+')[0];
}
