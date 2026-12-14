namespace ACL_SIM_2.Services.Simulator;

/// <summary>A value that changed, with the number its change event carries (as ProSim's would).</summary>
internal readonly record struct AircraftValueChange(AircraftValue Value, double NewValue);
