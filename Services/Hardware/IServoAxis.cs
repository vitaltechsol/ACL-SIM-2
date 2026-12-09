using ACL_SIM_2.Services.AxisControl;

namespace ACL_SIM_2.Services.Hardware
{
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
