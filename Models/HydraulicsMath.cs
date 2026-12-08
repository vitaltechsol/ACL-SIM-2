using System;

namespace ACL_SIM_2.Models
{
    /// <summary>
    /// The ProSim hydraulic values the axes need (one snapshot). Pressures are null until ProSim has sent them; the
    /// switches and lights default to their normal state (FLT CONTROL ON, standby not running, NWS normal).
    /// </summary>
    public readonly record struct HydraulicReadings(
        double? PressureA,
        double? PressureB,
        int FltControlA = HydraulicsMath.FltControlOn,
        int FltControlB = HydraulicsMath.FltControlOn,
        bool StandbyRudderOn = false,
        bool StandbyLowPressure = false,
        bool NoseWheelSteeringAlternate = false)
    {
        /// <summary>True once ProSim has sent both system pressures.</summary>
        public bool HasPressures => PressureA.HasValue && PressureB.HasValue;
    }

    /// <summary>
    /// How much hydraulic power reaches each axis's control, from the 737NG plumbing (HYDRAULICS.md):
    /// <list type="bullet">
    /// <item>Pitch (elevator), Roll (ailerons): system A or B, each only while its FLT CONTROL switch is ON.</item>
    /// <item>Rudder: the same, plus the standby system (STBY RUD ON and no standby low pressure).</item>
    /// <item>Tiller (nose wheel steering): system A, or system B with the NOSE WHEEL STEERING switch at ALT.</item>
    /// </list>
    /// The level 0..1 blends the torque from normal feel to Hydraulic Off Torque; <see cref="Powered"/> decides with
    /// hysteresis whether the axis counts as powered (self-centering, trim, status dot).
    /// </summary>
    public static class HydraulicsMath
    {
        /// <summary>FLT CONTROL switch positions (system.switches.S_OH_FLT_CTRL_A/B).</summary>
        public const int FltControlOff = 0, FltControlStandbyRudder = 1, FltControlOn = 2;

        /// <summary>
        /// At or below this pressure (psi) the control has no hydraulic power (level 0). ProSim leaves a few tens of psi
        /// on a system whose pumps are off (40 psi seen), which must count as none.
        /// </summary>
        public const double NoPowerPsi = 100;
        /// <summary>
        /// At or above this pressure (psi) the control has full hydraulic power (level 1): normal is ~3000 psi, ~2700 on
        /// the electric pumps only. In between the level follows the pressure linearly.
        /// </summary>
        public const double FullPowerPsi = 2700;
        /// <summary>Pressure the standby system supplies when it runs (ProSim: 2700 psi). ProSim has no standby pressure value, only lights.</summary>
        public const double StandbyPsi = 2700;

        /// <summary>A powered axis counts as unpowered once its supply falls to this pressure (psi) ...</summary>
        public const double PoweredOffPsi = 1400;
        /// <summary>... and an unpowered one as powered again once it rises to this, so a pressure near the edge cannot flip it back and forth.</summary>
        public const double PoweredOnPsi = 1600;
        /// <summary><see cref="PoweredOffPsi"/> as a power level (0.5).</summary>
        public static readonly double PoweredOffLevel = PowerLevel(PoweredOffPsi);
        /// <summary><see cref="PoweredOnPsi"/> as a power level (~0.58).</summary>
        public static readonly double PoweredOnLevel = PowerLevel(PoweredOnPsi);

        /// <summary>
        /// How fast (psi per second) the pressure the axes follow may change. ProSim's pressure value moves much faster
        /// than its lower display: measured 2990 → 1280 psi in 0.7 s with the pumps off and 50 → 2700 psi in 2.1 s
        /// with them on, while the display takes about 6 s each way (3000 psi / 6 s). The axes follow the display.
        /// </summary>
        public const double IndicatedPsiPerSecond = 500;

        /// <summary>
        /// Time (ms) the power level takes to cross from 0 to 1 at <see cref="IndicatedPsiPerSecond"/> (5.2 s): the
        /// torque blends between normal feel and Hydraulic Off Torque at that speed whatever ProSim's value does, and
        /// never steps (a torque step makes the drive release the effort it holds: wrong-way creep, then a lunge).
        /// </summary>
        public const int FadeMsPerFullSwing = (int)((FullPowerPsi - NoPowerPsi) / IndicatedPsiPerSecond * 1000);

        /// <summary>Hydraulic pressure (psi) reaching <paramref name="axisName"/>'s control.</summary>
        public static double SupplyPressure(string axisName, HydraulicReadings r)
        {
            var a = r.PressureA ?? 0.0;
            var b = r.PressureB ?? 0.0;

            if (Is(axisName, "Tiller"))
                return r.NoseWheelSteeringAlternate ? b : a;

            // FLT CONTROL OFF or STBY RUD shuts that system off from the ailerons, elevator and rudder.
            var flightControls = Math.Max(r.FltControlA == FltControlOn ? a : 0.0, r.FltControlB == FltControlOn ? b : 0.0);
            if (Is(axisName, "Rudder") && r.StandbyRudderOn && !r.StandbyLowPressure)
                return Math.Max(flightControls, StandbyPsi);
            return flightControls;
        }

        /// <summary>Hydraulic power level 0..1 for a supply pressure: 0 at <see cref="NoPowerPsi"/> and below, 1 at <see cref="FullPowerPsi"/> and above.</summary>
        public static double PowerLevel(double psi)
        {
            if (!(psi > NoPowerPsi)) return 0.0; // also maps NaN to 0
            return Math.Min(1.0, (psi - NoPowerPsi) / (FullPowerPsi - NoPowerPsi));
        }

        /// <summary>Target power level for <paramref name="axisName"/>: full while ProSim has not sent the pressures yet.</summary>
        public static double TargetLevel(string axisName, HydraulicReadings r)
            => r.HasPressures ? PowerLevel(SupplyPressure(axisName, r)) : 1.0;

        /// <summary>
        /// Share of the configured Self Centering Speed (Pn051) for Pitch / Rudder at power <paramref name="level"/> while
        /// the power comes back: 0 at <see cref="PoweredOnLevel"/> (1600 psi) rising as a square to 1 at full power, so a
        /// control left far off center while unpowered is brought back gently as the pressure builds (about 2.2 s) instead
        /// of snapping back at the configured speed (measured: 2000 encoder units in 50 ms). Only used on the way up.
        /// </summary>
        public static double CenteringSpeedFraction(double level)
        {
            if (!(level > PoweredOnLevel)) return 0.0; // also maps NaN to 0
            var x = Math.Min(1.0, (level - PoweredOnLevel) / (1.0 - PoweredOnLevel));
            return x * x;
        }

        /// <summary>Whether the axis counts as powered at <paramref name="level"/>, with hysteresis around the edge.</summary>
        public static bool Powered(bool wasPowered, double level)
            => wasPowered ? level > PoweredOffLevel : level >= PoweredOnLevel;

        /// <summary>
        /// Axes whose control does not self-center without hydraulic power (the drive's speed limit goes to 0 so the
        /// control stays where the pilot leaves it): Pitch (column) and Rudder (pedals). Roll and Tiller keep centering.
        /// </summary>
        public static bool StopsSelfCenteringWhenUnpowered(string axisName)
            => Is(axisName, "Pitch") || Is(axisName, "Rudder");

        /// <summary>Power level at <paramref name="nowTick"/> while it moves from <paramref name="from"/> (at <paramref name="startTick"/>) to <paramref name="to"/>, at the rate of <see cref="FadeMsPerFullSwing"/>.</summary>
        public static double Ramp(double from, double to, long startTick, long nowTick)
            => TorqueMath.LinearRamp(from, to, startTick, nowTick, Math.Abs(to - from) * FadeMsPerFullSwing);

        /// <summary>
        /// Hydraulic pressure (psi) the lower display shows at power <paramref name="level"/> (inverse of
        /// <see cref="PowerLevel"/> between <see cref="NoPowerPsi"/> and <see cref="FullPowerPsi"/>).
        /// </summary>
        public static double IndicatedPsi(double level) => NoPowerPsi + Clamp01(level) * (FullPowerPsi - NoPowerPsi);

        /// <summary>Torque (display scale) between Hydraulic Off Torque (level 0) and the normal feel (level 1).</summary>
        public static double Blend(double normalDisplayPercent, double hydraulicOffDisplayPercent, double level)
            => hydraulicOffDisplayPercent + Clamp01(level) * (normalDisplayPercent - hydraulicOffDisplayPercent);

        /// <summary><paramref name="value"/> limited to 0..1; NaN gives 0.</summary>
        public static double Clamp01(double value) => value > 0.0 ? Math.Min(1.0, value) : 0.0;

        private static bool Is(string axisName, string name) => string.Equals(axisName, name, StringComparison.OrdinalIgnoreCase);
    }
}
