namespace ACL_SIM_2.Services.Infrastructure;

/// <summary>The version of this build: <c>Version</c> in ACL-SIM-2.csproj, the only place it is set.</summary>
public static class AppVersion
{
    public static Version Current { get; } = ThreeParts(typeof(AppVersion).Assembly.GetName().Version ?? new Version(0, 0, 0));

    public static string Text { get; } = Current.ToString();

    /// <summary>2.1.0.0 as 2.1.0, so an assembly version equals a release's.</summary>
    internal static Version ThreeParts(Version version) => new(version.Major, version.Minor, Math.Max(0, version.Build));
}
