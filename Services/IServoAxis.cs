using System;

namespace ACL_SIM_2.Services
{
    /// <summary>
    /// A position snapshot read from the servo drive in a single locked Modbus transaction.
    /// All values are in axis encoder units with motor reversal already applied.
    /// </summary>
    /// <param name="Feedback">Where the motor physically is (Dn011/Dn012).</param>
    /// <param name="Deviation">Command minus feedback (Dn03, register 371). Large when a hand holds the control away from the command.</param>
    public readonly record struct ServoPositionSnapshot(double Feedback, double Deviation)
    {
        /// <summary>
        /// Where the drive is commanded to be. Relative moves are applied to this value, and the
        /// drive's position loop (the "spring") pulls the control toward it.
        /// </summary>
        public double Command => Feedback + Deviation;

        /// <summary>
        /// The drive reports Dn03 only up to ±9999 (trace 2026-12-07: a control held 10 553 units from its command read
        /// +9999 at two different positions). Beyond that <see cref="Command"/> is wrong by the excess.
        /// </summary>
        public const int DeviationLimit = 9999;

        /// <summary>The deviation reached the drive's reporting limit: <see cref="Command"/> cannot be trusted.</summary>
        public bool DeviationSaturated => IsSaturated(Deviation);

        /// <summary>Whether a Dn03 reading is at the drive's reporting limit (<see cref="DeviationLimit"/>).</summary>
        public static bool IsSaturated(double deviation) => Math.Abs(deviation) >= DeviationLimit;
    }

    /// <summary>
    /// Minimal servo operations needed by closed-loop routines such as
    /// <see cref="ReturnToCenterController"/>. Implemented by <see cref="AxisMovement"/>;
    /// tests use a simulated drive.
    /// </summary>
    public interface IServoAxis
    {
        /// <summary>True when the drive connection is available for commands and reads.</summary>
        bool IsAvailable { get; }

        /// <summary>Reads feedback and deviation fresh from the drive (not the cached poll value).</summary>
        ServoPositionSnapshot ReadPosition();

        /// <summary>Moves the command position by <paramref name="encoderUnits"/> (reversal applied internally).</summary>
        void MoveRelative(int encoderUnits, int rpm);

        /// <summary>Stops any in-flight move.</summary>
        void Stop();

        /// <summary>
        /// Turns on the drive's own linear acceleration/deceleration filter (AASD Pn109 = 1, Pn110 = ramp time) so a
        /// single move starts and stops gently instead of jumping straight to its speed. Disposing the result puts
        /// the previous drive setting back. Returns a handle that does nothing when the drive cannot be configured.
        /// </summary>
        IDisposable UseAccelRamp(int rampMs);
    }
}
