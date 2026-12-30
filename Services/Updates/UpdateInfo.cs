namespace ACL_SIM_2.Services.Updates;

/// <summary>A release on GitHub.</summary>
/// <param name="Url">Its zip, null when it has none (yet).</param>
/// <param name="Size">Of the zip in bytes, 0 when not known.</param>
/// <param name="Sha256">Of the zip in hex, null when GitHub does not give it.</param>
/// <param name="Notes">What is new, as Markdown.</param>
public sealed record UpdateInfo(Version Version, string? Url, long Size, string? Sha256, string Notes);
