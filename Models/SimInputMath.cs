namespace ACL_SIM_2.Models;

/// <summary>
/// The control position the app sends to the simulator when an axis sends its own position
/// (<see cref="AxisSettings.SendPositionToSimulator"/>): ProSim's axis scale, 0..1024 with 512 at center (the
/// scale the app reads from A_FC_*_CAPT), with two decimals. Full Left (Pitch: Full Forward) is 0, Full Right (Full
/// Back) 1024, each side scaled on its own calibrated distance, as the main window's % from center; beyond them the
/// value stays at 0 / 1024.
/// </summary>
public static class SimInputMath
{
    public const double SimAxisCenter = 512.0;
    public const double SimAxisMax = 1024.0;
    /// <summary>Decimals sent: ProSim's A_DOUBLE_FC_*_CAPT takes two.</summary>
    public const int Decimals = 2;

    /// <summary>The simulator axis value for a control <paramref name="fromCenter"/> encoder units from center.</summary>
    public static double ToSimAxis(double fromCenter, AxisSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var fraction = fromCenter >= 0
            ? fromCenter / Math.Max(1e-6, settings.FullRightPosition)
            : fromCenter / Math.Max(1e-6, Math.Abs(settings.FullLeftPosition));
        if (double.IsNaN(fraction)) fraction = 0;
        fraction = Math.Clamp(fraction, -1.0, 1.0);
        return Math.Round(SimAxisCenter + fraction * SimAxisCenter, Decimals, MidpointRounding.AwayFromZero);
    }
}
