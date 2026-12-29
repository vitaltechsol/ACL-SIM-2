using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Diagnostics;
using ACL_SIM_2.Services.Hardware;

namespace ACL_SIM_2.Services.AxisControl;

/// <summary>
/// The drive's speed loop mode (every axis with a drive): P only while the torque limits set the feel (flying,
/// trimming), PI while the motor positions the control or hydraulics are off (<see cref="WantsProportional"/>).
/// <see cref="Update"/> writes the mode when it changed; <see cref="AxisManager"/> calls it at the transitions and from
/// a 100 ms poll. PI -> P waits until the control rests on the drive command (<see cref="MayTurnProportional"/>).
/// Thread-safe: updates are serialized, and <see cref="Mode"/> may be read from any thread (the trace).
/// </summary>
public sealed class SpeedLoopController
{
    /// <summary>The control must rest on the drive command this long before the speed loop turns P only.</summary>
    public const int SettleMs = 300;
    /// <summary>Drive deviation (and control movement) counted as resting on the command: fraction of the travel (~50 units).</summary>
    public const double SettleTravel = 0.005;
    /// <summary>Drive torque counted as little effort (display %, at least Min Torque + 1).</summary>
    public const double SettleTorquePercent = 5.0;
    /// <summary>A wait shorter than this is the normal settle and is not logged; a longer one is logged again at 10 s and
    /// 1 min, then every 10 min (<see cref="NextWaitLogMs"/>).</summary>
    public const int WaitLogMs = 600;
    /// <summary>Drive monitors unreadable this long: switch to P without the check (as before it existed).</summary>
    public const int UnreadableMs = 3000;
    /// <summary>Trace at the start of a logged wait (once per wait).</summary>
    private const int WaitTraceMs = 4000;
    /// <summary>Trace after the switch to P that ends a logged wait.</summary>
    private const int SwitchTraceMs = 2000;

    /// <summary>How long the motor is off to clear the speed loop integral (<see cref="TurnProportionalClearingPush"/>).</summary>
    public const int MotorOffMs = 50;
    /// <summary>Wait after the motor is on again, before the drive is read or commanded.</summary>
    public const int MotorOnSettleMs = 30;
    /// <summary>Tries to switch the motor on again at once; after that every <see cref="Update"/> tries.</summary>
    private const int MotorOnTries = 3;
    /// <summary>Readings in a row with the drive pushing away from its command that count as a push left over.</summary>
    private const int WrongWayReadings = 2;
    /// <summary>Control movement between two readings below this is noise (encoder units).</summary>
    private const double WatchStillUnits = 3;

    private readonly ISpeedLoopDrive _drive;
    private readonly Axis _axis;
    private readonly Func<bool> _wantsProportional;
    private readonly Func<double> _latestEncoder;
    private readonly Func<double> _appliedTorqueDisplay;
    private readonly Action<string> _log;
    private readonly TrimTraceRecorder? _trace;
    private readonly Func<long> _clock;
    private readonly Action<int> _sleep;
    private readonly object _lock = new object();

    private int _mode; // SpeedLoopMode; written under _lock, read by the trace on the encoder thread

    // PI -> P waits until the drive rests on its command with little effort (MayTurnProportional). Guarded by _lock.
    private long _waitSinceTick;    // when the switch to P started waiting (0 = not waiting)
    private long _nextWaitLogMs;    // wait length at which the next "staying PI" line is due (0 = none logged yet)
    private long _settleSinceTick;  // first reading of the current run at rest on the command (0 = none)
    private double _settleEncoder;  // control position at the start of that run

    // After TurnProportionalClearingPush. Guarded by _lock (_watching also read by the poll).
    private bool _motorOff;          // the motor could not be switched on again: retried first thing by every update
    private bool _closed;            // Close: nothing may switch the motor off any more
    private volatile bool _watching; // looking for a push left over, until the control rests on the drive command
    private long _watchStartTick;
    private long _watchRestTick;     // first reading of the current run at rest (0 = none)
    private double _watchEncoder;    // control position at the last reading
    private int _wrongWay;           // readings in a row with the drive pushing away from its command

    /// <param name="drive">The drive (P / PI writes, torque and deviation reads).</param>
    /// <param name="axis">The axis (settings, hydraulics state for the log).</param>
    /// <param name="wantsProportional">Whether P only is wanted now (<see cref="WantsProportional"/>); evaluated inside the update lock.</param>
    /// <param name="latestEncoder">Latest control position (raw encoder units).</param>
    /// <param name="appliedTorqueDisplay">Torque limit last written to the drive (display %, NaN before the first).</param>
    /// <param name="log">An axis log line that also goes into the trace.</param>
    /// <param name="trace">Records a trace around long waits and the switch that ends them.</param>
    /// <param name="clock">Milliseconds (default <see cref="Environment.TickCount64"/>; tests pass their own).</param>
    /// <param name="sleep">Waits milliseconds (default <see cref="Thread.Sleep(int)"/>; tests pass their own).</param>
    public SpeedLoopController(ISpeedLoopDrive drive, Axis axis, Func<bool> wantsProportional, Func<double> latestEncoder,
        Func<double> appliedTorqueDisplay, Action<string> log, TrimTraceRecorder? trace = null, Func<long>? clock = null,
        Action<int>? sleep = null)
    {
        _drive = drive ?? throw new ArgumentNullException(nameof(drive));
        _axis = axis ?? throw new ArgumentNullException(nameof(axis));
        _wantsProportional = wantsProportional ?? throw new ArgumentNullException(nameof(wantsProportional));
        _latestEncoder = latestEncoder ?? throw new ArgumentNullException(nameof(latestEncoder));
        _appliedTorqueDisplay = appliedTorqueDisplay ?? throw new ArgumentNullException(nameof(appliedTorqueDisplay));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _trace = trace;
        _clock = clock ?? (() => Environment.TickCount64);
        _sleep = sleep ?? Thread.Sleep;
    }

    /// <summary>Speed loop mode last written to the drive.</summary>
    public SpeedLoopMode Mode => (SpeedLoopMode)Volatile.Read(ref _mode);

    /// <summary>After an override, until the control rests on the drive command: update more often.</summary>
    public bool IsWatchingForPush => _watching;

    /// <summary>
    /// Whether the drive's speed loop should be P only (no integral). Measured: with PI, a
    /// control resting 25 units off the drive command at Min Torque made the integral wind up; when the next trim
    /// raised the torque the drive kept pushing the old way ~500 ms at its full limit (598-unit jerk) although the
    /// command was already far the other way. P only cannot store that push. It does not close the last units against
    /// friction, which only matters while the motor positions the control: before the first centering, centering,
    /// autopilot (and its moving torque), return to trim and the position test keep PI. So does hydraulics off: Pitch
    /// and Rudder then set the motor speed limit (Pn051) to 0 so the control does not self-center and stays where the
    /// pilot leaves it, and the integral keeps it there (P only would let it creep under a light steady push like a
    /// damper). All axes, trim or not, so they feel the same.
    /// </summary>
    public static bool WantsProportional(bool centeringPerformed, bool centering, bool positionTest,
        bool returningToCenter, bool autopilotOn, bool motorIsMoving, bool isTrimming, bool hydraulicsOn)
        => centeringPerformed && hydraulicsOn && !centering && !positionTest && !returningToCenter && !autopilotOn
           && !(motorIsMoving && !isTrimming);

    /// <summary>
    /// Whether a drive reading counts as the control resting on the drive command with little effort: the deviation
    /// is readable and within <paramref name="maxDeviation"/>, and the drive torque (register scale) within
    /// <paramref name="maxTorqueRegister"/> and at most half the torque limit written to the drive
    /// (<paramref name="torqueLimitRegister"/>). A torque at its limit says nothing about the integral behind it: on hardware
    /// Roll rested on its command at +6 = the 2 % Min Torque limit, turned P, and the stored push, released
    /// as the positional torque rose off center, drove the control to the stop.
    /// </summary>
    public static bool DriveRestsOnCommand(int deviation, int driveTorque, double maxDeviation, int maxTorqueRegister,
        int torqueLimitRegister)
        => !ServoPositionSnapshot.IsSaturated(deviation) && Math.Abs(deviation) <= maxDeviation
           && Math.Abs(driveTorque) <= maxTorqueRegister && 2 * Math.Abs(driveTorque) <= torqueLimitRegister;

    /// <summary>Writes the speed loop mode (<see cref="WantsProportional"/>) to the drive when it changed.</summary>
    public void Update()
    {
        lock (_lock)
        {
            if (!_drive.IsAvailable)
            {
                Volatile.Write(ref _mode, (int)SpeedLoopMode.Unknown); // after a reconnect the drive may be back to its default
                ResetSettle();
                _watching = false;
                return;
            }

            if (_motorOff && !TrySwitchMotorOn()) return; // before anything else

            var proportional = _wantsProportional();
            var mode = proportional ? SpeedLoopMode.P : SpeedLoopMode.PI;
            if (Mode == mode)
            {
                ResetSettle();
                if (_watching) WatchForPush();
                return;
            }

            var settledNote = "";
            if (proportional && !MayTurnProportional(out settledNote)) return; // still PI; checked again at the next poll
            if (!_drive.SetProportionalControl(proportional)) return; // retried on the next pass

            Volatile.Write(ref _mode, (int)mode);
            _watching = false;
            _log(proportional
                ? "Speed loop: P only (torque limits set the feel; no stored push)" + settledNote
                : _axis.HydraulicsOn ? "Speed loop: PI (the motor positions the control)" : "Speed loop: PI (hydraulics off: control stays where it is left)");
        }
    }

    /// <summary>
    /// Turns the speed loop P only without waiting for the control to rest (<see cref="MayTurnProportional"/>), after a
    /// manual autopilot override: the motor is switched off for <see cref="MotorOffMs"/>, which is to clear the integral
    /// wound up against the pilot's hand, and comes back on P only. The manual does not say that switching off clears it,
    /// so the drive is watched until the control rests on its command (<see cref="WatchForPush"/>). The drive command may
    /// be somewhere else afterwards: read it before the next move. Blocks for the time it takes. False = not done (P only
    /// not wanted now, or the drive could not be written): the normal rules apply.
    /// </summary>
    public bool TurnProportionalClearingPush()
    {
        lock (_lock)
        {
            if (_closed || _motorOff || !_drive.IsAvailable || !_wantsProportional()) return false;
            if (Mode == SpeedLoopMode.P) return true; // P only stores nothing

            var before = ReadingText();
            // Unknown until all of it worked, so the next update writes the mode again.
            Volatile.Write(ref _mode, (int)SpeedLoopMode.Unknown);
            ResetSettle();
            _motorOff = true; // also when the write reports a failure: it may have reached the drive
            var off = _drive.SetServoEnabled(false);
            var turned = false;
            try
            {
                if (off)
                {
                    _sleep(MotorOffMs);
                    turned = _drive.SetProportionalControl(true); // while off: PI would wind up again at once
                }
            }
            finally
            {
                for (var i = 0; i < MotorOnTries && !TrySwitchMotorOn(); i++) _sleep(MotorOnSettleMs);
            }

            if (_motorOff)
            {
                _log("After override: THE MOTOR COULD NOT BE SWITCHED ON AGAIN, retrying until the drive answers");
                return false;
            }
            if (!turned)
            {
                _log("After override: the stored push could not be cleared (drive write failed), staying PI until the control rests");
                return false;
            }

            _sleep(MotorOnSettleMs);
            Volatile.Write(ref _mode, (int)SpeedLoopMode.P);
            _watchStartTick = _clock();
            _watchRestTick = 0;
            _watchEncoder = _latestEncoder();
            _wrongWay = 0;
            _watching = _drive.HasMonitors;
            _log($"Speed loop: P only right after the override, motor switched off and on to clear the stored push ({before} before, {ReadingText()} after)");
            return true;
        }
    }

    /// <summary>The axis is being closed: waits for a motor switch-off in progress, and allows no further one.</summary>
    public void Close()
    {
        lock (_lock)
        {
            _closed = true;
            if (_motorOff) TrySwitchMotorOn();
        }
    }

    // Caller holds _lock.
    private bool TrySwitchMotorOn()
    {
        if (_drive.SetServoEnabled(true)) _motorOff = false;
        return !_motorOff;
    }

    private string ReadingText()
        => _drive.HasMonitors && _drive.TryReadMonitors(out var torque, out var deviation)
            ? $"drive torque {torque:+0;-0;0}, deviation {deviation:+0;-0;0}"
            : "drive torque not readable";

    /// <summary>
    /// Whether the drive pushes the control away from its command, which P only cannot do by itself: its torque points to
    /// the command (measured: every reading of the traces checked), except while it brakes a control already moving there.
    /// So something is left in the integral. <paramref name="push"/> and <paramref name="deviation"/> in app sign,
    /// <paramref name="moved"/> = control movement since the last reading.
    /// </summary>
    public static bool PushesAwayFromCommand(int push, int deviation, double moved, double maxDeviation, int torqueLimitRegister)
        => Math.Abs(deviation) > maxDeviation
           && Math.Sign(push) == -Math.Sign(deviation)
           && 2 * Math.Abs(push) >= torqueLimitRegister
           && !(Math.Abs(moved) > WatchStillUnits && Math.Sign(moved) == Math.Sign(deviation));

    /// <summary>
    /// After <see cref="TurnProportionalClearingPush"/>: back to PI, which winds the integral down, when the drive pushes the
    /// control away from its command (P only would drive it to the stop). Ends once the control rests on the command.
    /// Caller holds _lock.
    /// </summary>
    private void WatchForPush()
    {
        if (!_drive.TryReadMonitors(out var torque, out var deviation)) return;
        var now = _clock();
        var encoder = _latestEncoder();
        var moved = encoder - _watchEncoder;
        _watchEncoder = encoder;
        var limits = CurrentRestLimits();

        var push = _axis.Settings.ReversedMotor ? -torque : torque; // the deviation is in app sign, the torque is not
        _wrongWay = PushesAwayFromCommand(push, deviation, moved, limits.Deviation, limits.TorqueLimit) ? _wrongWay + 1 : 0;
        if (_wrongWay >= WrongWayReadings)
        {
            if (!_drive.SetProportionalControl(false)) return; // retried at the next update
            Volatile.Write(ref _mode, (int)SpeedLoopMode.PI);
            _watching = false;
            _log($"Speed loop: back to PI, the drive still pushes away from its command {now - _watchStartTick} ms after the override " +
                 $"(control {encoder:F0}, deviation {deviation:+0;-0;0}, drive torque {torque:+0;-0;0}): switching the motor off did not clear the stored push");
            return;
        }

        if (!DriveRestsOnCommand(deviation, torque, limits.Deviation, limits.Torque, limits.TorqueLimit) || Math.Abs(moved) > WatchStillUnits)
        {
            _watchRestTick = 0;
            return;
        }
        if (_watchRestTick == 0) _watchRestTick = now;
        if (now - _watchRestTick < SettleMs) return;
        _watching = false;
        _log($"After override: the control rests on the drive command {_watchRestTick - _watchStartTick} ms after the motor was switched on again " +
             $"(control {encoder:F0}, deviation {deviation:+0;-0;0}, drive torque {torque:+0;-0;0})");
    }

    /// <summary>What counts as resting on the command now (<see cref="DriveRestsOnCommand"/>): deviation, drive torque, torque limit written.</summary>
    private (double Deviation, int Torque, int TorqueLimit) CurrentRestLimits()
    {
        var settings = _axis.Settings;
        return (TrimMath.TravelUnits(settings, SettleTravel, minUnits: 10),
            TorqueMath.ToRegisterValue(Math.Max(SettleTorquePercent, settings.MinTorquePercent + 1.0)),
            TorqueMath.ToRegisterValue(_appliedTorqueDisplay()));
    }

    private void ResetSettle()
    {
        _waitSinceTick = 0;
        _nextWaitLogMs = 0;
        _settleSinceTick = 0;
    }

    /// <summary>
    /// Wait length at which the next "staying PI" line is due after one logged at <paramref name="waitedMs"/>: 10 s,
    /// 1 min, then every 10 min.
    /// </summary>
    public static long NextWaitLogMs(long waitedMs)
        => waitedMs < 10_000 ? 10_000
         : waitedMs < 60_000 ? 60_000
         : (waitedMs / 600_000 + 1) * 600_000;

    /// <summary>
    /// What still keeps the speed loop PI, for the log: the conditions of <see cref="DriveRestsOnCommand"/> not met,
    /// or the control still moving.
    /// </summary>
    public static string WaitReasons(int deviation, int driveTorque, double maxDeviation, int maxTorqueRegister,
        int torqueLimitRegister, bool moving)
    {
        var reasons = new List<string>();
        if (ServoPositionSnapshot.IsSaturated(deviation))
            reasons.Add($"deviation {deviation:+0;-0;0} at the reporting limit");
        else if (Math.Abs(deviation) > maxDeviation)
            reasons.Add($"deviation {deviation:+0;-0;0} beyond {maxDeviation:F0}");
        if (Math.Abs(driveTorque) > maxTorqueRegister)
            reasons.Add($"drive torque {driveTorque:+0;-0;0} beyond {maxTorqueRegister}");
        if (2 * Math.Abs(driveTorque) > torqueLimitRegister)
            reasons.Add($"drive torque {driveTorque:+0;-0;0} more than half the torque limit written ({torqueLimitRegister}): the integral may hold more behind it");
        if (moving)
            reasons.Add("control still moving");
        return string.Join("; ", reasons);
    }

    /// <summary>
    /// PI -> P only once the speed loop integral holds little: the control has rested on the drive command for
    /// <see cref="SettleMs"/> with low drive torque. The drive KEEPS the integral when the PC input turns the loop P
    /// only, and P alone can no longer wind it down. Measured (Roll): hydraulics off (PI, Hydraulic
    /// Off Torque), the control held 3600 units right of center wound the integral up; power back, P only, the control
    /// released went through center to the left stop and stayed there, the drive pushing left at its full limit (+132)
    /// against a command 10 000 units to the right. Under PI the integral winds down as the control comes back, so the
    /// switch waits (logged when it takes longer than the normal settle, see <see cref="NextWaitLogMs"/>). Caller holds
    /// _lock.
    /// </summary>
    private bool MayTurnProportional(out string note)
    {
        note = "";
        if (!_drive.HasMonitors) return true; // nothing to read: switch as before
        var now = _clock();
        if (_waitSinceTick == 0) _waitSinceTick = now;
        if (!_drive.TryReadMonitors(out var torque, out var deviation))
        {
            if (now - _waitSinceTick < UnreadableMs) return false;
            note = " (drive torque / deviation unreadable: switched without checking that the control rests)";
            ResetSettle();
            return true;
        }

        var encoder = _latestEncoder();
        var (maxDeviation, maxTorque, torqueLimit) = CurrentRestLimits();
        var rests = DriveRestsOnCommand(deviation, torque, maxDeviation, maxTorque, torqueLimit);
        var moving = rests && _settleSinceTick != 0 && Math.Abs(encoder - _settleEncoder) > maxDeviation;
        if (moving) rests = false; // still moving through the command

        var waited = now - _waitSinceTick;
        if (!rests)
        {
            _settleSinceTick = 0;
            if (waited >= Math.Max(WaitLogMs, _nextWaitLogMs))
            {
                // Trace the start of a long wait once, not all of it: a trace reads the drive on every encoder reading,
                // which halves the torque update rate, and a hand on the control can keep the wait going for minutes.
                // The switch itself is traced below.
                if (_nextWaitLogMs == 0)
                    _trace?.Hold(TrimTraceRecorder.Now, TrimTraceRecorder.Now + WaitTraceMs, "speed-loop");
                _nextWaitLogMs = NextWaitLogMs(waited);
                _log($"Speed loop: staying PI until the control rests on the drive command ({FormatWait(waited)} so far, " +
                     $"next note at {FormatWait(_nextWaitLogMs)}): control {encoder:F0}, deviation {deviation:+0;-0;0}, " +
                     $"drive torque {torque:+0;-0;0}; waiting for: " +
                     WaitReasons(deviation, torque, maxDeviation, maxTorque, torqueLimit, moving));
            }
            return false;
        }

        if (_settleSinceTick == 0)
        {
            _settleSinceTick = now;
            _settleEncoder = encoder;
        }
        if (now - _settleSinceTick < SettleMs) return false;

        // A logged wait ends: trace the switch to P (the history before it and SwitchTraceMs after).
        if (_nextWaitLogMs != 0)
            _trace?.Hold(TrimTraceRecorder.Now, TrimTraceRecorder.Now + SwitchTraceMs, "speed-loop");
        note = waited >= WaitLogMs
            ? $" after waiting {FormatWait(waited)} for the control to rest on the drive command (deviation {deviation:+0;-0;0}, drive torque {torque:+0;-0;0})"
            : $" (deviation {deviation:+0;-0;0}, drive torque {torque:+0;-0;0})";
        ResetSettle();
        return true;
    }

    private static string FormatWait(long ms)
        => ms < 10_000 ? $"{ms} ms"
         : ms < 120_000 ? $"{ms / 1000} s"
         : $"{ms / 60_000} min {ms / 1000 % 60} s";
}
