namespace ACL_SIM_2.Services.Simulator;

/// <summary>
/// How a PMDG aircraft's autopilot is disconnected: <paramref name="ButtonEvent"/> (the pilot's yoke button) is
/// clicked and released; if the autopilot is still on a second later, <paramref name="FallbackEvent"/> is clicked
/// (null: none), and <paramref name="FallbackNote"/> logged (what the pilot must do about it).
/// </summary>
internal sealed record PmdgApDisconnect(int ButtonEvent, int? FallbackEvent, string FallbackNote);
