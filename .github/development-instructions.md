# AI Developer Notes

Rules and hard-won lessons that are not obvious from the code. User-facing behavior is documented in `MANUAL.md`; `ManualBehaviorTests` pins the code to it, so change both together.

## Layout
- WPF app, one motor/drive per axis (Pitch, Roll, Rudder, Tiller), all over RS485/Modbus. `AxisModbusRegistry` owns one shared `ModbusClient` + lock per axis; nothing else opens connections.
- `AxisManager` (per axis) owns torque, autopilot tracking, trim and centering. The simulator is behind `IAircraftManager` (`ProSimManager`, registered via DI in `App.xaml.cs`).
- Tests (`ACL-SIM-2.Tests`) run the real logic against `SimulatedServo` / `SimulatedJoystick`.

## Positions and centering
- `FullLeftPosition` (negative) and `FullRightPosition` (positive) are **distances from center**, not absolute encoder values. `CenterPosition` is always 0; the raw encoder center is never persisted.
- `EncoderCenterOffset` is 0 at startup and set by `AxisManager.CenterToProSimPositionAsync` (Center Controls) so `rawEncoder - EncoderCenterOffset == 0` at center. ProSim axis range is 0–1024, center 512.
- Centering is done by `CenteringController` (approach, slow two-direction sweep with a line fit, park). The learned encoder-per-ProSim gain is saved to `CenteringGain` and ignored if `ReversedMotor` changed since.
- Auto-center on startup waits on `AutoCenterGate` (ProSim connected, every enabled drive answering, ProSim value received).
- Calibration: `AxisSetupViewModel.SetCenter()` sets `EncoderCenterOffset` to the raw encoder; `_calibrationDisplayOffset` only makes the setup window show center as 0.

## Torque
- One rule set: `Axis.ComputeTorque` → `TorqueMath`. Modes: Calibration (0), Moving (`MovingTorquePercentage`, not while trimming), HydraulicsOff (`HydraulicOffTorquePercent`), Positional (Min at center → Max at full travel, per-side normalization, + trim assist + airspeed + stall).
- Display scale 0–100; drive registers 0–300 (`TorqueMath.ToRegisterValue`). The same value goes to both torque registers (`SetTorqueBoth`, skipped when unchanged).
- Torque is computed and written on the encoder thread under the Modbus lock (`AxisManager.ApplyTorque`); `UpdateTorqueAsync` re-applies it after state changes.
- Airspeed torque (Pitch only, positional mode only): `SPEED_IAS` 0..500 scales 0..`AirspeedAdditionalTorquePercent`. Airspeed-triggered refreshes are throttled to 50 ms.
- Pitch only: hydraulics off sends centering speed 0; hydraulics on restores `ConvertCenteringSpeedToActual(SelfCenteringSpeed)`. Skipped while centering is running (`ProSimManager_OnHydraulicsAvailableChanged`).

## Motor motion
- RPM settings are whole numbers. The software ramp in `AxisMovement.MoveToward` never commands below `MIN_RAMP_RPM = 1` (accel ramp and decel clamp).
- `MotorAccelParam2Ms` blends the linear ramp toward a smoothstep S-curve; blend = `Param2 / (Param1 / 2)` clamped to [0, 1].
- Autopilot tracking (`StartAutopilotTrackingLoop`) low-pass filters the ProSim target with `TargetFilterAlpha` (1 = none; UI `MotionSmoothingPercent` is the inverse) and throttles `MoveToward` to `MinMotorCommandIntervalMs`. The setup window's position test loop does the same.
- Autopilot override: drive external torque (register 370) above Moving Torque + `AutopilotOverridePercent` stops the motor once and asks ProSim to disengage (`AutopilotOverrideDetector`); never command the motor again against the hand. `ReturnToCenterController` then returns to the trimmed center.
- Setup/save must not re-center while the autopilot is active.

## Trim (Roll, Rudder)
- Scaling (`TrimMath`): roll ProSim ±9 → ±50% of travel, rudder ±15 → ±50%.
- Trim center = `_trimBaseCenterOffset` (the last Center Controls result) + `TrimPercentToEncoderOffset`. Always computed from that base, never from the current `EncoderCenterOffset` or encoder. Each trim move sets `EncoderCenterOffset` to the trim center; `FullLeft`/`FullRight` stay relative, so torque is centered on the trim.
- Trim is ignored during calibration, autopilot, return-to-center and before the first centering. After Center Controls the last trim value is re-applied from the new base.
- `RunTrimMoveLoopAsync` (latest value wins): one relative move per new trim value (~every 210 ms) at `TrimRpmFor` (the RPM that makes the move last until the next one, usually 1; a fixed 8 RPM moved-then-stopped). The drive smoothing filter (`UseAccelRamp(500)`) is on while trimming. Size moves from `issuedEnd`, never the lagging drive command (adds distance twice). Never send Pstop during trim.
- `IsTrimming` keeps torque in Positional mode (not Moving Torque) even while the motor moves.
- Trim assist: Min Torque is blended toward `EffectiveTrimTorquePercent` (unset = 4× Min, capped at Max) by `Axis.TrimAssistLevel`, which always ramps over the full 500 ms (`TorqueMath.TrimAssistRamp`). Lessons from hardware:
  - A torque step (or a quicker rise) releases the drive's wound-up effort: wrong-way creep, then a lunge.
  - The jerk at trim start (4–598 units the wrong way) was the drive's speed-loop integral: a control resting a few units short of the command at Min Torque winds it up, and the next torque rise released it, the drive pushing the old way at its full limit ~500 ms after the command had reversed (trace 2026-12-07). Fixed at the source by the P-only speed loop (below). Tried and removed on the way: assist on the trim-direction torque register only (Pn008/Pn009, worse on hardware); delaying the assist until the control moves / a timeout; "rest sync" (moving the command onto a resting control). None is needed with P-only.
  - The assist still waits while the drive command is behind the control in the trim direction (`TrimMath.TrimAssistMayStart`): the drive pulls toward its command, so more torque then pulls the control the wrong way. Once started, the trim settles no earlier than the assist is fully up.
  - End of trim is decided from the trim value and the issued moves only, never the control position (a hand on the control kept Trim Torque on; `TrimLoopTests`).
  - Assist is full while the motor moves the control, however closely it follows.
  - A control that gets ahead of the moving trim center is held by hand: no assist for the rest of that trim (`Axis.TrimControlHeld`, cleared at the next trim or a direction change).
  - Except a control the last trim left there (within 0.2 % of travel of `_trimRestPosition`) or one lagging behind when the trim reverses mid-trim: `Axis.TrimHeldDetectionArmed` is false until the trim center has reached it. With P-only the wheel can stop far short (173 units measured); the reversed trim then saw it 156 "ahead", latched held and ran at Min Torque.
  - No fixed zone around the trim center (torque jumped at the zone edge). Also tried and removed: sag hold at rest and slower fade-in on strained starts.
- Tolerances are fractions of calibrated travel (`TrimMath.TravelUnits`); counts per motor rev = `AxisMovement.CountsPerRev`.
- Speed loop P / PI (every axis with a drive; `AxisManager.WantsProportionalSpeedLoop`, `AxisMovement.SetProportionalControl`): the drive's PC input (function 21; Pn069 bit 5 = communication control, Pn071 bit 5 = state, active-low; needs Pn182 = 100, written by `InitServo`, which `SetProportionalControl` runs first) makes the speed loop P only, which removes the integral that wound up. P only while flying/trimming; PI before the first centering and during centering, autopilot, return to trim and the position test (they need the integral to land exactly), and while hydraulics are off (Pitch jams with Pn051 = 0; P only would let the column creep like a damper). Applied right away at those transitions (`RequestSpeedLoopUpdate`; centering awaits it) and by a 100 ms poll for anything else (`RunSpeedLoopModeLoopAsync`, e.g. a reconnect). `SetBitLow/High` hold the Modbus lock across read-modify-write so the PC bit and the move trigger bits in Pn071 cannot undo each other.
- Drive manual (`Driver Docs/servo-manual.pdf`): register 51 written as "Self Centering Speed" is Pn051, the motor speed limit (r/min); register 192 written as "Dampening" is Pn192, the current loop proportional gain; register 371 is Dn03 (position deviation), monitors start at 368 = Dn00.
- Every trim (Roll, Rudder) writes a trace to `%APPDATA%\ACL-SIM-2\trim-traces\` (`TrimTraceRecorder`, fed from `AxisManager.OnEncoderRead`): 2 s history, the trim, 1.5 s after; drive torque Dn02 and deviation Dn03 come from one extra read of registers 370–371, only while a trim is traced. `TrimJumpDetector` logs JUMP lines (≥ 0.1 % of travel against the trim direction, or ≥ 5 % of travel per second). Trim loop messages go through `TrimLog` so they land in the trace too. Traces use `Stopwatch` time: `Environment.TickCount64` (~16 ms steps) is too coarse for speed.
- Check any trim change on hardware with the trim traces: trim out and back, including a reversal after the control has rested, and read the summary and JUMP lines. (The automated `--trim-test` runner was removed once the fix was found; the runs it recorded on 2026-12-04/05 are in `%APPDATA%\ACL-SIM-2\trim-tests\`.)
