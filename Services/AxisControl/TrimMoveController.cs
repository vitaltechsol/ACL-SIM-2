using ACL_SIM_2.Models;
using ACL_SIM_2.Services.Diagnostics;
using ACL_SIM_2.Services.Hardware;

namespace ACL_SIM_2.Services.AxisControl
{
    /// <summary>
    /// Follows the ProSim trim (Roll, Rudder) with relative drive moves and the trim assist. <see cref="Schedule"/> a new
    /// trim value (latest value wins); one loop runs while trimming (<see cref="RunAsync"/>). The time comes from an
    /// injectable clock and delay, so tests can run it on simulated time (<c>SimulatedServo</c>).
    /// </summary>
    public sealed class TrimMoveController
    {
        /// <summary>How often the trim loop checks for a new trim value.</summary>
        public const int PollMs = 100;
        /// <summary>Expected time between trim moves before it has been measured (100 ms poll + sending the move).</summary>
        public const int ExpectedIntervalMs = 220;
        /// <summary>Drive position smoothing filter (Pn110) while trimming: blends the whole-RPM trim moves.</summary>
        public const int DriveFilterMs = 500;
        /// <summary>Drive command error at the end of a trim move that gets corrected (fraction of the calibrated travel per side).</summary>
        public const double ToleranceTravel = 0.0005;
        /// <summary>Trim assist gate (TrimMath.TrimAssistMayStart): a drive command this far behind the control (~3 units) counts as behind.</summary>
        public const double AssistGateTravel = 0.0003;
        /// <summary>A control within this fraction of travel (~20 units) of where the last trim left it has not been moved since.</summary>
        public const double LeftByLastTrimTravel = 0.002;

        private readonly IServoAxis _servo;
        private readonly Axis _axis;
        private readonly ITrimHost _host;
        private readonly Action<string> _log;
        private readonly TrimTraceRecorder? _trace;
        private readonly Func<long> _clock;
        private readonly Func<int, Task> _delay;

        private readonly object _commandLock = new object();
        private double _pendingTrimPercent; // guarded by _commandLock
        private long _requestSeq;           // guarded by _commandLock
        private bool _loopRunning;          // guarded by _commandLock
        private double _restPosition = double.NaN; // control position when the last trim finished (trim loop only)

        /// <summary>The trim loop started last (also a restart), for tests to wait on; null before the first trim.</summary>
        internal Task? LoopTask { get; private set; }

        /// <param name="servo">The drive (moves, position reads, smoothing filter).</param>
        /// <param name="axis">The axis (trim assist, held detection, IsTrimming, center offset, settings).</param>
        /// <param name="host">What the owning axis manager provides.</param>
        /// <param name="log">An axis log line that also goes into the trace.</param>
        /// <param name="trace">Records the trace around each trim.</param>
        /// <param name="clock">Milliseconds (default <see cref="Environment.TickCount64"/>).</param>
        /// <param name="delay">Waits that many milliseconds (default <see cref="Task.Delay(int)"/>).</param>
        public TrimMoveController(IServoAxis servo, Axis axis, ITrimHost host, Action<string> log, TrimTraceRecorder? trace = null,
            Func<long>? clock = null, Func<int, Task>? delay = null)
        {
            _servo = servo ?? throw new ArgumentNullException(nameof(servo));
            _axis = axis ?? throw new ArgumentNullException(nameof(axis));
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _trace = trace;
            _clock = clock ?? (() => Environment.TickCount64);
            _delay = delay ?? (ms => Task.Delay(ms));
        }

        /// <summary>When the issued trim moves, including the drive's smoothing filter, have run (the trim is then settled).</summary>
        public static long MovesSettledTick(long movesDoneTick) => movesDoneTick + DriveFilterMs + 50;

        /// <summary>
        /// Whole RPM (1..max) at which <paramref name="units"/> take about <paramref name="intervalMs"/>, so a move lasts
        /// until the next one is expected instead of sprinting and stopping.
        /// </summary>
        public static int RpmFor(int units, double intervalMs, int maxRpm)
        {
            var rpm = Math.Abs(units) / (Math.Max(1, intervalMs) * AxisMovement.UnitsPerMsAtOneRpm);
            return (int)Math.Clamp(Math.Round(rpm), 1, Math.Max(1, maxRpm));
        }

        /// <summary>A new trim value (percent of travel): the latest value wins; starts the loop if it is not running.</summary>
        public void Schedule(double trimPercent)
        {
            var shouldStartLoop = false;

            lock (_commandLock)
            {
                _pendingTrimPercent = trimPercent;
                _requestSeq++;

                if (!_loopRunning)
                {
                    _loopRunning = true;
                    shouldStartLoop = true;
                }
            }

            if (shouldStartLoop)
            {
                LoopTask = Task.Run(RunAsync);
            }
        }

        /// <summary>
        /// Follows the ProSim trim (latest value wins). Measured on hardware:
        /// <list type="bullet">
        /// <item>One relative move per new trim value (about every 210 ms), at the speed that makes it last until the next one
        ///       (a held trim needs about 1 RPM). A fixed 8 RPM finished each step in ~30 ms and then stood still.</item>
        /// <item>The drive's position smoothing filter blends those whole-RPM moves while trimming.</item>
        /// <item>Moves are sized from where the issued moves end, not from the drive's current command, which lags while
        ///       moves and the filter are still running (that would add the distance twice).</item>
        /// <item>The trim assist (Trim Torque near the trim center) ramps in and out over 500 ms instead of switching, so the
        ///       torque limit never jumps. Once the trim has stopped changing and the issued moves have run, it fades back to
        ///       Min Torque. That is decided from the trim and the moves only, never from where the control is, so a hand
        ///       moving the control right after a trim cannot keep the torque up.</item>
        /// <item>When a trim starts or reverses, the assist waits while the drive command is still behind the control
        ///       (<see cref="TrimMath.TrimAssistMayStart"/>): more torque then would pull the control the wrong way, toward
        ///       the command. Once it started, the trim settles no earlier than when it has fully ramped up, so a short trim
        ///       still gets it.</item>
        /// </list>
        /// </summary>
        private async Task RunAsync()
        {
            var axis = _axis;
            var servo = _servo.IsAvailable;
            // Scales with the calibrated travel, so it means the same on any gearing.
            var toleranceUnits = TrimMath.TravelUnits(axis.Settings, ToleranceTravel);
            var gateUnits = TrimMath.TravelUnits(axis.Settings, AssistGateTravel);
            var gateDirection = 0;                // trim direction the assist gate is set up for (0 = no move yet)
            var assistGateOpen = false;           // the assist may ramp up
            var gateStartTick = 0L;               // when the trim started / reversed
            var assistFullTick = 0L;              // when the assist is fully up after the gate opened
            var applied = double.NaN;   // trim percent last sent to the motor
            var target = double.NaN;    // its trim center (encoder units)
            var issuedEnd = double.NaN; // where the drive command ends once the issued moves have run
            var movesDoneTick = 0L;     // when the issued pulses should be finished
            var lastSendTick = 0L;
            double intervalMs = ExpectedIntervalMs;
            long consumedSeq;
            var released = false;
            IDisposable? filter = null;

            lock (_commandLock) consumedSeq = _requestSeq;

            bool TrimChanged()
            {
                lock (_commandLock)
                    return double.IsNaN(applied) || Math.Abs(_pendingTrimPercent - applied) > 0.01;
            }

            // Waits up to maxMs while keepWaiting() holds; false when the trim changed or trimming must stop.
            async Task<bool> WaitAsync(long maxMs, Func<bool> keepWaiting, Action? eachStep = null)
            {
                var end = _clock() + maxMs;
                while (_clock() < end && keepWaiting())
                {
                    await _delay(20);
                    if (_host.IsTrimBlocked || TrimChanged()) return false;
                    eachStep?.Invoke();
                }
                return true;
            }

            void MoveToLatestTrim()
            {
                lock (_commandLock)
                {
                    applied = _pendingTrimPercent;
                    consumedSeq = _requestSeq;
                }
                // Always from the ORIGINAL base center, never from the current encoder.
                var previousCenter = axis.EncoderCenterOffset;
                target = _host.TrimBaseCenter + TrimMath.TrimPercentToEncoderOffset(applied, axis.Settings);
                // Which way the trim center moves: a control ahead of it is held by hand (Axis.NoteTrimControlPosition).
                var moveDirection = Math.Abs(target - previousCenter) > 0.5 ? Math.Sign(target - previousCenter) : 0;
                if (moveDirection != 0)
                    axis.TrimDirection = moveDirection;
                // A trim that starts or reverses waits until the drive command is no longer behind the control before
                // the assist rises (TrimMath.TrimAssistMayStart).
                if (moveDirection != 0 && moveDirection != gateDirection)
                {
                    // A reversal within this trim: the control lagging behind the old direction is now "ahead" of the new
                    // one. That is the motor's lag, not a hand: held detection arms once the trim center has reached it.
                    if (gateDirection != 0 && !axis.TrimControlHeld)
                        axis.TrimHeldDetectionArmed = false;
                    CloseAssistGate(moveDirection);
                }
                if (moveDirection != 0)
                    _trace?.SetDirection(moveDirection, TrimTraceRecorder.Now); // jumps measured from here
                _host.ApplyCenterOffset(target);
                _host.UpdateTorque();

                var units = double.IsNaN(issuedEnd) ? 0 : (int)Math.Round(target - issuedEnd);
                if (units == 0) return;

                var now = _clock();
                if (lastSendTick > 0)
                    intervalMs = 0.7 * intervalMs + 0.3 * Math.Clamp(now - lastSendTick, 50, 1000);
                var rpm = RpmFor(units, intervalMs, axis.Settings.MotorSpeedRpm);
                _servo.MoveRelative(units, rpm);
                issuedEnd += units;
                lastSendTick = now;
                movesDoneTick = Math.Max(now, movesDoneTick) + (long)Math.Ceiling(Math.Abs(units) / (rpm * AxisMovement.UnitsPerMsAtOneRpm));
                _log($"Trim move {units} @ {rpm} RPM (interval {intervalMs:F0} ms)");
            }

            void CloseAssistGate(int direction)
            {
                var now = _clock();
                gateDirection = direction;
                // Already fully up (a reversal while the motor moves the control): no rise left that could release anything.
                if (assistGateOpen && axis.TrimAssistLevel(now) >= 0.99) return;
                assistGateOpen = false;
                gateStartTick = now;
                axis.SetTrimAssist(axis.TrimAssistLevel(now), now); // hold it where it is (normally Min Torque)
            }

            // Opens the assist gate once the drive command is no longer behind the control (TrimMath.TrimAssistMayStart).
            void UpdateAssistGate()
            {
                if (assistGateOpen || gateDirection == 0) return;
                if (servo)
                {
                    try
                    {
                        var snap = _servo.ReadPosition();
                        if (!TrimMath.TrimAssistMayStart(gateDirection, snap.Command, snap.Feedback, gateUnits)) return;
                    }
                    catch
                    {
                        // Drive not readable: nothing to wait for that we could see, start as without a drive.
                    }
                }

                var now = _clock();
                assistGateOpen = true;
                assistFullTick = now + TorqueMath.TrimAssistFadeMs;
                axis.SetTrimAssist(1.0, now);
                _host.UpdateTorque();
                if (servo && now - gateStartTick > PollMs)
                    _log($"Trim assist ramps up {now - gateStartTick} ms after the trim started (the drive command has passed the control)");
            }

            // The trim is settled when the issued moves (and the drive filter) have run and, if the assist started, it has
            // fully ramped up, so even a short trim gets Trim Torque. Time-based only, never from where the control is.
            long SettledTick()
            {
                var settled = MovesSettledTick(movesDoneTick);
                return assistGateOpen ? Math.Max(settled, assistFullTick) : settled;
            }

            axis.TrimControlHeld = false;
            // A control still where the last trim left it (it stopped short) is not held by hand, even if the new trim
            // finds it "ahead": held detection arms once the trim center has reached it. One moved since may be a hand.
            var startPosition = _host.LatestEncoderPosition;
            var leftByLastTrim = !double.IsNaN(_restPosition)
                && Math.Abs(startPosition - _restPosition) <= TrimMath.TravelUnits(axis.Settings, LeftByLastTrimTravel);
            axis.TrimHeldDetectionArmed = !leftByLastTrim;
            axis.IsTrimming = true;
            _trace?.BeginTrim(TrimTraceRecorder.Now);
            if (leftByLastTrim && Math.Abs(startPosition - axis.EncoderCenterOffset) > TrimMath.TravelUnits(axis.Settings, ToleranceTravel))
                _log($"Trim: control at {startPosition:F0} is where the last trim left it ({startPosition - axis.EncoderCenterOffset:+0;-0} from the trim center): " +
                     "not counted as held by hand");

            try
            {
                if (servo)
                {
                    filter = _servo.UseAccelRamp(DriveFilterMs);
                    var start = _servo.ReadPosition();
                    issuedEnd = start.Command;
                    if (start.DeviationSaturated)
                    {
                        // A hand holds the control too far from the command for the drive to report it: the issued trim
                        // moves left the command on the trim center, so size the moves from there.
                        issuedEnd = axis.EncoderCenterOffset;
                        _log($"Trim start: drive deviation at its reporting limit ({start.Deviation:+0;-0}), command taken as the trim center {issuedEnd:F0}");
                    }
                    var driveTorque = _host.TryReadDriveTorque(out var t) ? $"{t:+0;-0;0} %" : "?";
                    // The state the trim starts from: a gap between the drive command and the control is what jerked.
                    _log($"Trim start: encoder {start.Feedback:F0}, drive command {start.Command:F0} (gap {start.Deviation:+0;-0;0}), " +
                         $"trim center {axis.EncoderCenterOffset:F0}, torque limit {_host.AppliedTorqueDisplay:F1} %, drive torque {driveTorque}");
                }

                while (!_host.IsTrimBlocked)
                {
                    if (_host.IsSimPaused)
                    {
                        // SetSimPaused stopped the drive part-way: once unpaused, start again from where its command is.
                        while (_host.IsSimPaused && !_host.IsTrimBlocked) await _delay(PollMs);
                        await _delay(DriveFilterMs);
                        if (servo) issuedEnd = _servo.ReadPosition().Command;
                        applied = double.NaN;
                        continue;
                    }

                    // ---- Follow the trim: one move per new value ----
                    if (TrimChanged()) MoveToLatestTrim();
                    UpdateAssistGate();
                    if (assistGateOpen) axis.SetTrimAssist(1.0, _clock()); // (again) after a fade-out
                    await _delay(PollMs);
                    UpdateAssistGate();
                    // A control ahead of the moving trim center is held by hand: no assist for it (Axis.TrimControlHeld).
                    var wasHeld = axis.TrimControlHeld;
                    axis.NoteTrimControlPosition(_host.LatestEncoderPosition);
                    if (!wasHeld && axis.TrimControlHeld)
                        _log($"Trim: control at {_host.LatestEncoderPosition:F0} is ahead of the trim center {axis.EncoderCenterOffset:F0}: " +
                             "counted as held by hand, no Trim Torque for the rest of this trim");
                    if (TrimChanged() || _host.IsSimPaused) continue;

                    // ---- The trim stopped: let the last move, the drive filter and the assist ramp finish ----
                    if (!await WaitAsync(10_000, () => _clock() < SettledTick(), UpdateAssistGate)) continue;

                    // ---- Make sure the drive holds exactly the trim center (a safety net; normally already there) ----
                    if (servo)
                    {
                        var snap = _servo.ReadPosition();
                        var command = snap.Command;
                        var error = (int)Math.Round(target - command);
                        if (snap.DeviationSaturated)
                        {
                            // Command unknown (Dn03 capped at ±9999): "correcting" from it moved the trim center by
                            // hundreds of units (trace 2026-12-07, +547 then -507). Leave the command alone.
                            _log($"Trim: control {snap.Feedback:F0} is held beyond the drive's deviation reporting limit: drive command not checked");
                        }
                        else if (Math.Abs(error) > toleranceUnits)
                        {
                            _log($"Trim: drive command {command:F0} is {error} from the trim center {target:F0}, correcting");
                            _servo.MoveRelative(error, 1);
                            issuedEnd = target;
                            movesDoneTick = _clock() + (long)Math.Ceiling(Math.Abs(error) / AxisMovement.UnitsPerMsAtOneRpm);
                            continue;
                        }
                    }

                    // ---- Trim done: fade the assist out, back to Min Torque ----
                    // Decided from the trim and the issued moves only, never from where the control is: a hand moving
                    // the control right after a trim must not keep the torque up.
                    axis.SetTrimAssist(0.0, _clock());
                    _trace?.AddEvent(TrimTraceRecorder.Now, "trim settled: assist fading out");
                    if (!await WaitAsync(TorqueMath.TrimAssistFadeMs, () => true)) continue;

                    lock (_commandLock)
                    {
                        if (Math.Abs(_pendingTrimPercent - applied) <= 0.01)
                        {
                            _loopRunning = false;
                            axis.IsTrimming = false;
                            released = true;
                        }
                    }
                    if (released) break;
                }
            }
            catch (Exception ex)
            {
                _log($"Trim move failed: {ex.Message}");
            }
            finally
            {
                filter?.Dispose();
                // Before a possible restart below, whose BeginTrim then carries the same trace on.
                _trace?.EndTrim(TrimTraceRecorder.Now);
                _restPosition = _host.LatestEncoderPosition; // where this trim left the control

                if (!released)
                {
                    var shouldRestart = false;
                    lock (_commandLock)
                    {
                        // A trim value that arrived while this loop was exiting must not be lost.
                        if (!_host.IsTrimBlocked && _requestSeq != consumedSeq)
                        {
                            shouldRestart = true;
                        }
                        else
                        {
                            _loopRunning = false;
                            axis.IsTrimming = false;
                        }
                    }

                    if (shouldRestart)
                        LoopTask = Task.Run(RunAsync);
                    else
                        axis.SetTrimAssist(0.0, _clock()); // interrupted: never leave the assist up
                }

                _host.UpdateTorque();
            }
        }
    }
}
