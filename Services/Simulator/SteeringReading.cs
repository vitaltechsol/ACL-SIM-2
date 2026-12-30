using System.Runtime.InteropServices;

namespace ACL_SIM_2.Services.Simulator;

/// <summary>
/// The steering values read from MSFS, in the order <see cref="NoseWheelLimiter"/> asks for them: the controls'
/// inputs (-1..1), the nose wheel's angle in degrees and as a part of the aircraft's full angle, and the limit set.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct SteeringReading
{
    public double Rudder, Tiller, WheelDegrees, WheelPct, LimitDegrees;
}
