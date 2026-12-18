# ACL-SIM 2.0 – User Manual

> **Active Control Loading for Flight Simulator**
> AASD servo motors controlled over RS-485 via ProSim-AR 737.

---

## Table of Contents

1. [Installation](#1-installation)
2. [Quick Start](#2-quick-start)
3. [Main Window](#3-main-window)
4. [Settings](#4-global-settings)
5. [Axis Setup – How to Open](#5-axis-setup--how-to-open)
6. [Axis Setup – Connection](#6-axis-setup--connection)
7. [Axis Setup – Position Calibration](#7-axis-setup--position-calibration)
8. [Axis Setup – Torque Settings](#8-axis-setup--torque-settings)
9. [Axis Setup – Self Centering / Movement](#9-axis-setup--self-centering--movement)
10. [Axis Setup – Auto Pilot / Trim](#10-axis-setup--auto-pilot--trim)
11. [Axis Setup – Hydraulics](#11-axis-setup--hydraulics)
12. [Axis Setup – Position Movement Test](#12-axis-setup--position-movement-test)
13. [Axis Setup – Pitch Extras *(Pitch only)*](#13-axis-setup--pitch-extras-pitch-only)
14. [Axis Setup – Tiller Extras *(Tiller only)*](#14-axis-setup--tiller-extras-tiller-only)
15. [Per-Axis Feature Summary](#15-per-axis-feature-summary)
16. [Saving Settings](#16-saving-settings)

---

## 1. Installation

1. Download the latest release zip from [https://github.com/vitaltechsol/ACL-SIM-2/releases/](https://github.com/vitaltechsol/ACL-SIM-2/releases/).
2. Extract the zip archive and copy the extracted folder to your preferred location (e.g. `C:\ACL-SIM-2`).
3. Double-click `ACL-SIM-2.exe` to launch the application.

> **Note:** No installer is required. All settings are stored in your Windows roaming profile (`%APPDATA%\ACL-SIM-2`) and are preserved across updates.

---

## 2. Quick Start

Follow these steps to get up and running for the first time:

1. Make sure all your axes are fully calibrated in Windows USB Joysticks and ProSim Flight controls (with MSFS + PMDG 737: in MSFS's controls, see §4).
2. Click **Settings** in the top-left of the main window, choose the simulator, enter the ProSim IP address (or the MSFS PC IP), then click **Save** (restart ACL-SIM if you changed the simulator).
3. Click **Connect** to establish a connection to the simulator.
4. On the main window, check the **Enable** checkbox next to the axis you want to configure (Pitch, Roll, Rudder, or Tiller).
5. Click **Setup** for that axis, enter the **RS485 IP** address of the gateway adapter and select the correct **Driver ID** for the motor driver.
6. Click **Calibrate** and follow the on-screen steps to define the center, full-left, and full-right positions.
7. Review the remaining settings (Torque, Self Centering, Autopilot, etc.) and click **Save** when finished.
8. Repeat steps 4–7 for each additional axis.
9. Click **Center All** on the main window to home all enabled axes.
10. The system is ready to use.
> **Tip:** Enable **Auto Connect** and **Auto Center on Startup** in Settings for a fully automated startup routine on subsequent sessions. **All axes must be auto-centered after every restart**

---

## 3. Main Window

The main window shows a live dashboard for all four axes: **Pitch**, **Roll**, **Rudder**, and **Tiller**.

| Element | Description |
|---|---|
| **Settings** | Opens the global settings window. |
| **Center All** | Commands all enabled axes to find their physical center point simultaneously. The simulator is paused during centering (MSFS: the aircraft is frozen in place instead, MSFS keeps running, so the control positions keep updating). A banner across each axis card shows that it is centering, with the encoder and the sim axis value still visible. Each axis first raises its torque gradually to Moving Torque over 3 seconds (so the controls do not jump), then moves smoothly toward center, then sweeps slowly through center once in each direction to find exactly where ProSim reads it as centered, and parks there. Keep hands off the controls while this runs (a few seconds). The first run on an axis also makes a small test move to learn its direction; this is remembered for later runs. An axis that sends its own position to the simulator (§7, Send Position to Simulator) is centered on its left hard stop instead. |
| **Connect / Disconnect** | Connects or disconnects from ProSim. |
| **Enable checkbox** | Enables or disables an axis. Turning an axis off stops its motor and closes its RS485 connection; disabled axes send no motor commands. Turning it on connects to the drive again (the choice is saved at once). |
| **Setup button** | Opens the Axis Setup window for that axis. |
| **Encoder** value | Raw encoder position relative to the calibrated center (0 = center). |
| **Encoder bar** | Visual bar showing how far off center the axis is. |
| **Torque** display | Current torque level being sent to the motor (0–100 display scale). |
| **% from center** | How far the control is from center as a percentage of its full range. |
| **RS485 dot** | Green = connected to the motor driver. Gray/red = disconnected. |
| **Hydraulics dot** | Green = this control has hydraulic power in ProSim. Red = no hydraulic power for this control (see §11: each axis has its own systems). |
| **Auto Pilot dot** | Green = ProSim autopilot is engaged on this axis. |
| **Moving dot** | Orange = motor is actively commanding movement. |
| **Log** | Status messages: connections, centering, speed loop changes, trim summaries (with diagnostic traces on), and any error (a failed motor command, a settings file that cannot be read, …). The window keeps the last 100 lines; every line also goes to a file, one per run, in `%APPDATA%\ACL-SIM-2\logs\` (the newest 20 are kept), with each axis's simulator position while that axis centers. |

When you close the application, each enabled axis sends its motor one stop command before its connection is closed.

---

## 4. Global Settings

Open by clicking **Settings** in the top-left of the main window.

| Setting | Default | Description |
|---|---|---|
| **Simulator** | ProSim-AR 737 | **ProSim-AR 737**, or **MSFS + PMDG 737** (Microsoft Flight Simulator with the PMDG 737, without ProSim; see below). A change applies when ACL-SIM restarts. |
| **ProSim IP** | `127.0.0.1` | (ProSim) IP address of the machine running ProSim-AR. Use `127.0.0.1` if on the same PC. |
| **MSFS PC IP** | `127.0.0.1` | (MSFS) IP address of the PC running MSFS. Use `127.0.0.1` if on the same PC. |
| **SimConnect port** | `500` | (MSFS, other PC only) The port of the network listener in that PC's `SimConnect.xml` (see below). |
| **Auto connect to simulator** | Off | When enabled, ACL-SIM automatically connects to the simulator when the application starts. Saves one manual click per session. |
| **Auto center axis on startup** | Off | When enabled, *Center Controls* runs automatically on startup as soon as the simulator is connected, every enabled axis's motor driver is responding, and the simulator has sent the axis positions (it waits up to 30 seconds, logging what it is waiting for, then centers the axes that are ready). Useful for a fully automated startup routine. Requires hydraulics to be available and ProSim to be running. |
| **Record diagnostic traces** | Off | Records trim, hydraulic power and speed loop traces to `%APPDATA%\ACL-SIM-2\trim-traces\` for troubleshooting (see *Trim traces* below). While a trace runs, every encoder reading also reads the drive's torque, which halves the torque update rate: leave it off for flying. A change applies at the next start. |

> **Tip – Auto Connect + Auto Center:** Enable both for a hands-off startup. The application will connect to ProSim and immediately center all axes without any interaction.

> **Warning – Auto Center:** If the simulator is not yet in a stable state (e.g., still loading), auto-centering may produce incorrect results. Disable this and use the manual **Center Controls** button instead if you experience issues.

Click **Save** to persist changes. Changes take effect on the next application start.

### MSFS + PMDG 737 (without ProSim)

ACL-SIM can read Microsoft Flight Simulator (2024, or 2020) with the PMDG 737 directly, over SimConnect, on the same PC or on another PC on the network. The motors, drives and axis settings are the same as with ProSim.

**On the MSFS PC:**

1. **PMDG data.** Add these lines to `737NG3_Options.ini` (in the PMDG 737's `work` folder; search the MSFS folders for that name), then restart MSFS:
   ```ini
   [SDK]
   EnableDataBroadcast=1
   ```
   Without it ACL-SIM gets no autopilot, hydraulics or autopilot disconnect, and logs "No PMDG 737 data".
2. **Only if ACL-SIM runs on another PC:** close MSFS and add a network listener to its `SimConnect.xml` (MSFS 2024 Store: `%LOCALAPPDATA%\Packages\Microsoft.Limitless_8wekyb3d8bbwe\LocalCache`, Steam: `%APPDATA%\Microsoft Flight Simulator 2024`; MSFS 2020 Store: `%LOCALAPPDATA%\Packages\Microsoft.FlightSimulator_8wekyb3d8bbwe\LocalCache`, Steam: `%APPDATA%\Microsoft Flight Simulator`), inside `<SimBase.Document>`:
   ```xml
   <SimConnect.Comm>
     <Descr>ACL-SIM-2</Descr>
     <Protocol>IPv4</Protocol>
     <Scope>global</Scope>
     <Address>0.0.0.0</Address>
     <MaxClients>64</MaxClients>
     <Port>500</Port>
     <DisableNagle>True</DisableNagle>
   </SimConnect.Comm>
   ```
   and open that port in its firewall (PowerShell as Administrator: `netsh advfirewall firewall add rule name="SimConnect 500" dir=in action=allow protocol=TCP localport=500`).
3. **Your control inputs** (yoke, pedals, tiller USB boards) are assigned in MSFS on that PC, as for any controller.

**In ACL-SIM:** Settings → **Simulator: MSFS + PMDG 737**, the **MSFS PC IP** (and port), Save, restart ACL-SIM, Connect. To reach another PC, ACL-SIM writes `SimConnect.cfg` into its own folder, which must be writable.

**What it reads:**

| ACL-SIM uses | From MSFS / PMDG 737 |
|---|---|
| Your control positions (Center Controls, Sim axis) | MSFS `YOKE Y/X POSITION`, `RUDDER PEDAL POSITION`, `STEER INPUT CONTROL` (with Send position to simulator, §7: what ACL-SIM sends, through `AXIS_ELEVATOR_SET`, `AXIS_AILERONS_SET`, `AXIS_RUDDER_SET`, `STEERING_SET`) |
| Autopilot position of column and wheel | MSFS `YOKE Y/X INDICATOR` (the controls as the PMDG draws them) |
| Autopilot engaged (pitch / roll) | PMDG `AFS_ControlsPitch` / `AFS_ControlsRoll` |
| Hydraulics (§11) | PMDG pressures A / B, FLT CONTROL switches, standby lights, NOSE WHEEL STEERING (details in HYDRAULICS.md) |
| Airspeed, stall, pause | MSFS `AIRSPEED INDICATED`, `STALL WARNING` (stick shaker torque), pause state |

**Differences from ProSim:**

- **Aileron and rudder trim are not supported (not implemented).** The PMDG does not publish its aileron or rudder trim position (MSFS's trim values stay 0 and the PMDG data has none), so ACL-SIM does not know the trim: the wheel and pedals do not move with it, and the main window's trim values stay 0. The trim still works in the simulator: the PMDG applies it itself. Center Controls on Roll assumes no aileron trim: with aileron trim set, the PMDG adds it to your wheel input, so the wheel is centered off by the trim. Trim to 0 before centering.
- **Autopilot disconnect** (override, §10): ACL-SIM presses the captain's yoke **AP disconnect** button. If the autopilot is still engaged a second later it uses the MCP **disengage bar**, which stays down: raise it before engaging the autopilot again (the log says so).
- **Hydraulic pressures** come from values PMDG does not document. If a PMDG update moves them, ACL-SIM notices (impossible values, or values that disagree with the FLT CONTROL LOW PRESSURE lights), logs it once, and from then on follows the lights: full power or none, still changing gradually like the display.
- **Center Controls does not pause MSFS**: it freezes the aircraft in place (position, altitude, attitude) and lifts the freeze when done. Paused, MSFS stops updating your control positions, which the centering reads throughout. If you paused MSFS yourself, it is unpaused for the centering and paused again after. If MSFS stays paused (a menu or its settings are open, or active pause is on), nothing is centered and nothing moves: the log says so. Close the menu or unpause MSFS, then center again.
- **Center Controls** learns its gain again the first time after switching simulator (a small test move), since each simulator reads your controls from its own input.

---

## 5. Axis Setup – How to Open

1. Locate the axis panel on the main window (Pitch, Roll, Rudder, or Tiller).
2. Make sure the axis **Enable** checkbox is checked.
3. Click the **Setup** button on that panel.
4. The Axis Setup window opens. The window title shows the axis name.

Each axis has its own independent setup window. You can open multiple at the same time.

> **Live Preview:** Many sliders in the Auto Pilot / Trim section apply changes to the motor immediately while autopilot or a position test is active. You do not need to save first to hear the effect — but you **must click Save** to persist the change between sessions.

---

## 6. Axis Setup – Connection

These settings tell ACL-SIM how to communicate with the motor driver for this specific axis.

| Setting | Range | Description |
|---|---|---|
| **RS485 IP** | Any valid IP | IP address of the RS-485 to Ethernet gateway. Each axis should have its own adapter/IP. |
| **Driver ID** | 1 – 10 | Modbus unit identifier (slave address) for this axis's AASD servo driver. Each driver on the bus must have a unique ID. Typically: Pitch=1, Roll=2, Rudder=3, Tiller=4. |
| **Motor Reversed** | On/Off | Flips the encoder sign and all movement directions. Enable if the motor is wired or physically mounted in reverse — the encoder bar and all percentages will still read correctly after enabling this. |

> **Changing IP or Driver ID:** click **Save**: the axis stops its motor, disconnects and reconnects with the new settings at once (the log shows "Connection settings changed - encoder and torque control reconnected"). While the autopilot is engaged on the axis the reconnection is skipped (the log says so); save again once the autopilot is off.

**Drive parameters.** As soon as the drive answers, ACL-SIM writes it the **Self Centering Speed** and **Motor Response** (§9) and logs "Drive parameters sent". It writes them again after any lost connection or read error, since the drive may have restarted with its own stored values.

---

## 7. Axis Setup – Position Calibration

This section defines the physical travel range of the control. Calibration must be performed once for each axis before normal operation.

### Live Displays

| Display | Description |
|---|---|
| **Current Encoder** | Live encoder value, shifted so that center reads `0.00` during calibration. |
| **Sim** | Current simulator axis position (ProSim, or MSFS's reading of your control) mapped to −100% … +100%. **Green** when the simulator reads near center (within ±10%). **Red** otherwise. |
| **Full Left / Center / Full Right** | The three calibrated reference points. Center is always `0`. Left is always negative. Right is always positive. |

### Calibration Procedure

Click **Calibrate** to enter calibration mode. Torque is set to zero during calibration so you can move the controls freely.

Follow the sequential steps that appear:

| Step | Button | Action |
|---|---|---|
| **1** | Set Center | Hold the control at the neutral/center position and click. This defines encoder `0`. |
| **2** | Set Full Left (Pitch: Set Full Forward) | Move the control to full left (or full forward for pitch) and click. Stores the negative distance from center. |
| **3** | Set Full Right (Pitch: Set Full Back) | Move the control to full right (or full back for pitch) and click. Stores the positive distance from center. |
| **4** | Done | Bring the control back to center. **Done** is offered only once it is within 5 % of the shorter side's travel of the center set at step 1: the **CENTER** lamp lights green, the **HANDS OFF** lamp turns amber and the window says in red: *Click Done, then let go of the control. The controls will move.* Click **Done** and keep hands clear: the motor's own target is first set to where the control is (so it pulls the control nowhere), then the torque comes back gradually (over about a second, never in one step) and the control may move. |

**The lamps** under the readouts show where each step wants the control: **LEFT**, **CENTER**, **RIGHT** (Pitch: **FWD**, **CENTER**, **AFT**), and **HANDS OFF**.

| Lamp | Meaning |
|---|---|
| Light blue, pulsing | This step: move the control there. |
| Grey outline | Recorded in an earlier step. |
| Green | The control is there now (step 4: back at center; Send position to simulator, last step: that end reached). |
| HANDS OFF amber | The control will move when you click Done: let go of it then. |
| HANDS OFF red, pulsing | The motor is moving the control (centering, or finding the stops): do not touch it. |

What **Done** does:

- **Saves the calibration at once** (no need to click Save for it; closing the window keeps it).
- **Detects a reversed motor:** if Full Left came out to the right of Full Right, both distances are flipped and **Motor Reversed** is turned on.
- **Marks the axis calibrated** when Full Left and Full Right were both set. Until an axis is calibrated, it is never centered: **Center All** (and auto-center) skips it and says so in the log, and Done shows a warning instead of centering. A new installation starts with every axis uncalibrated; axes calibrated with an earlier version count as calibrated.
- **Keeps the current center when you skip Set Center:** you can redo only the end points without touching the center.
- **Finds the Moving Torque** before the motor moves the control on its own (keep hands off; the window says *Finding ideal moving torque*): the torque rises gradually from 0 to 5 %, then 3 points at a time (each reached gradually, about 4 % per second). A move at a torque too low to move the control smoothly is stopped as soon as the control falls behind, before the motor can build up a push that would make it lunge once the control breaks free. At each torque the motor makes one move at 8 RPM (the speed of centering and of finding the stops) on the longer side only (the other side moves the same), alternately out from center and back to it: first over a quarter of that side, until a move is smooth (the control keeps up with the motor without sticking and jumping); then, since the ends need more torque, out to 85 % of that side, still rising until smooth. That torque plus 15 % of it becomes **Moving Torque**, saved at once and shown on its slider (smooth at 20 % gives 23 %). If no torque up to 90 % is smooth, the Moving Torque set before is kept and nothing more runs: the toast says the calibration failed, and the log shows each torque tried.
- **Centers the axis** (the same routine as **Center All**, for this axis only): the autopilot is disengaged, the simulator is paused during the run (MSFS: the aircraft is frozen in place) and the window shows a small centering banner, with the positions still readable. Keep hands off the control. The centering keeps running if you close the window, and closing the window never starts another one.

> **Why relative distances?** The system stores Full Left and Full Right as encoder counts *relative to center* (not absolute values). This means if you run **Center Controls** again later, the full travel range scales correctly with the new center — you do not need to recalibrate after every centering run.

> **Pitch naming:** For the pitch axis the labels read *Full Forward* (nose down / stick forward) and *Full Back* (nose up / stick back) instead of Left/Right.

### Send Position to Simulator

Normally the simulator reads each control from its own hardware (a potentiometer or USB board) and ACL-SIM only moves and loads it. With **Send position to simulator** on (switch at the top of Position Calibration; on for an axis set up for the first time, while an axis whose settings were saved by an earlier version keeps it off until you turn it on), ACL-SIM sends the control's position to the simulator itself, read from the motor's encoder, which is more precise:

| Simulator | Sent to |
|---|---|
| ProSim | `system.analog.A_DOUBLE_FC_ELEVATOR_CAPT` (Pitch), `…_AILERON_CAPT` (Roll), `…_RUDDER_CAPT` (Rudder), `…_TILLER_CAPT` (Tiller): 0 … 1024 with 512 at center, two decimals |
| MSFS + PMDG | MSFS events `AXIS_ELEVATOR_SET`, `AXIS_AILERONS_SET`, `AXIS_RUDDER_SET`, `STEERING_SET` (−16383 … +16383) |

- **Scale:** Full Left (Pitch: Full Forward) is 0, center 512, Full Right (Full Back) 1024, each side scaled on its own distance from center; beyond them the value stays at 0 / 1024. On Roll and Rudder the trim moves the control off center, and the simulator sees that, as it would from a potentiometer.
- **Remove the control's own input from the simulator** (ProSim: the A_FC_* analog input of that control; MSFS: unbind that axis in its controls), or both inputs move the same control. With MSFS, ACL-SIM logs it if MSFS reads a control back the other way from what is sent.
- **When it is sent:** only once the axis has been centered (the center is unknown before), and not while it is centering or being calibrated. After a restart, nothing is sent until Center Controls has run.
- **Where it shows:** a blue **SIM** marker next to the axis name in the main window. In Position Calibration, *This axis needs calibrating. Click Calibrate.* shows in amber while Center All would skip the axis (not calibrated, or with Send position to simulator its end stops not measured yet); the log says which. The calibration ends with *✓ Calibration complete*.

**Calibrating with Send position to simulator on** takes three steps: by hand, by the motor, by hand again.

| Step | What you do | What happens |
|---|---|---|
| **1. By hand** | Set Center, Full Left, Full Right (Pitch: Forward / Back), bring the control back to center (the CENTER lamp lights), then **Done**, and let go: the window says in red that the controls will move. The steps read *Step 1 of 5* … *Step 5 of 5* (4 without Send position to simulator). | The center and the ends are recorded at torque 0. |
| **2. The motor** | Hands off (the HANDS OFF lamp is red). | The motor first finds the Moving Torque (as for every axis, above). Then, at that Moving Torque and 8 RPM, the motor drives the control into its left (forward) stop, then its right (back) stop, and parks it at the center you set. The axis and its linkage have slack: the motor pushes the stops further than your hand did. How far each stop lies from Full Left / Full Right is saved (the log shows it, e.g. *differences -202 / +203*); Center All uses it. |
| **3. By hand, at flight torque** | Move the control to both ends as you would in flight (each end's lamp lights green once you got to 95 % of the Full Left / Full Right you set), then click **Accept Range** (the only button shown in this step: Calibrate is hidden until it is done). | The normal torque is back, and the position is sent to the simulator. The window shows how far you get each way against Full Left / Full Right, and what the simulator gets there. In flight the motor pushes back at Max Torque near the ends, so you usually get a little less far than at step 1 (about 5 simulator units short at the ends, 2026-12-16): Accept Range moves an end you did not reach in to where you got, so the simulator reads full deflection there. An end you reached or passed is kept, and so is one you did not get to 95 % of (so an end is moved in by at most 5 %): the message after Accept Range says for each end whether it was moved in, reached, or not reached. The stops the motor found stay where they are, so Center All still finds the same center. |

If a stop is found more than 25 % away from the end you set (a hand held the control, or an end was not set at its stop), nothing is saved at step 2, the control is moved to center directly, step 3 is skipped, and Center All will not center the axis until it is calibrated again. Closing the window during step 3 keeps steps 1 and 2 (already saved) and drops the range not accepted. The Sim display is not checked during steps 1 and 2 (it only shows what ACL-SIM sends). Setting the center or an end again needs a new Done with Set Center before Center All centers the axis.

After each centering the log shows the range sent as it grows: *Sent to the simulator since centering: 0.00 .. 1024.00 (control -10380 / +9900 units from center); Full Left / Right -10380 / +9900*, so an end still short shows which side, and by how much.

**Center without the simulator: the left hard stop.** The simulator now only reads back what ACL-SIM sends, so Center Controls cannot center against it. Instead, the motor drives the control into its left (Pitch: forward) mechanical stop (no limit switches) the same way as at calibration (Moving Torque, 8 RPM), found when the control stops following the motor, and backs off at once so it does not keep pushing. The center is that stop plus its distance from center as the motor found it at calibration (Full Left plus the difference saved), so the slack cancels out, and the control is parked there. The simulator's full travel stays Full Left / Full Right as set by hand. Keep hands off the control while this runs: a hand that stops the control early is taken for the stop, and the center comes out wrong. If the control started further from the stop than the travel, or no stop is found within 1.25 times the travel, the axis is not centered and the log says why. Without a calibration whose stops were measured by the motor, Center Controls does not center the axis.

---

## 8. Axis Setup – Torque Settings

Controls how much resistance the motor applies at rest, as a function of how far the control is deflected from center.

**Scale:** All values are 0–100 (display). Internally mapped to 0–300 (actual motor torque units).

| Setting | Default | Range | Description |
|---|---|---|---|
| **Min Torque** | 5 | 0 – 100 | Torque applied at dead center. This is the baseline "feel" with the control untouched. |
| **Max Torque** | 30 | 0 – 100 | Torque applied at full deflection (Full Left or Full Right). |

Between center and the limits, torque increases linearly from Min to Max proportional to how far the control is displaced.

The torque is recalculated and sent to the motor after every encoder reading (about every 10 ms), and is only re-sent when the value changes. Changes to Min / Max Torque therefore take effect on the motor right away, even before you click Save (Save is still required to keep them).

**While trimming** (Roll and Rudder), position-based torque stays active, measured from the new trimmed center, so the control resists being pushed away from the trim position. While the motor moves the control to the new trim position, the torque is raised to **Trim Torque** (see [Section 10](#10-axis-setup--auto-pilot--trim)) so it has enough force to finish the trim move. The raise does not apply to a control held by hand ahead of the trim (more than 0.5% of travel ahead of the moving trim position): it keeps plain position torque, which falls to Min Torque when the trim position reaches it and rises again as the trim moves on past it. A control that is still where the previous trim left it (it stopped short of the trim position), where the return to trim after an autopilot disconnect left it (after a manual override that return runs at the normal torque, so friction can stop the wheel short), or that lags behind when you reverse the trim, is not treated as held: the raise waits until the trim position has passed it and then drags it along. When a trim starts (or reverses), the raise waits while the motor is still pulling the control toward its previous position, so the control does not kick toward the opposite side; it then fades in over half a second. Even a short trim gets the full raise before it fades out. As soon as the trim stops changing and the motor has finished its last trim move, it fades back to Min Torque over half a second, so you can take the control by hand right after trimming.

**Smooth starts** (all axes). At rest, friction can stop the control a few units short of where the motor is told to hold it. With the drive's normal speed control, the drive then kept building up its push, and released it as a jerk toward the opposite side when the torque rose (a trim, or airspeed and stall torque on Pitch). So on every axis (Pitch, Roll, Rudder, Tiller) the drive's speed control runs in **proportional-only** mode while you fly and trim: it pushes in proportion to the gap and cannot store anything up, and all controls feel the same. It switches back to its normal mode (with integral action, which lands precisely) whenever the motor positions the control: Center Controls, autopilot, the return to trim after the autopilot disengages, and the position test. It also stays in normal mode while the axis has no hydraulic power (§11): Pitch and Rudder then do not self-center, and proportional-only control would let the control creep under a light push. Each switch is logged ("Speed loop: P only" / "Speed loop: PI").

The switch back to proportional-only waits until the control rests on the position the drive holds it at, with little effort from the drive, for 0.3 s: the drive keeps the push it has stored up when it changes mode, and switching while the control is held away (for example when hydraulic power comes back with your hand on it) let that push drive the released control to its stop. If you keep holding the control, the wait can last a while; the log then says "Speed loop: staying PI until the control rests on the drive command" with what it is waiting for, once the wait passes 0.6 s, then after 10 s, after 1 min, then every 10 min. Let go of the control and it switches.

This uses the drive's PC input (function 21) over Modbus and needs the drive's Pn182 at 100 (its default), which the app writes when it sets up the drive.

> **Tip:** A typical realistic setup uses a Min around 5–15 and a Max around 25–50. The difference between Min and Max determines how much the feel changes across travel.

---

## 9. Axis Setup – Self Centering / Movement

Controls the motor's built-in self-centering behavior (the return-to-center spring force).

| Setting | Default | Range | Internal Scale | Description |
|---|---|---|---|---|
| **Self Centering Speed** | 50 | 1 – 100 | 0 – 1000 (actual) | How quickly the motor returns the control to center when released. Sent directly to the motor's centering speed register. |
| **Motor Response** | 10 | 0 – 100 | 5 – 1000 (actual) | How quickly the motor reacts: the drive's current loop gain (Pn192). Formerly called **Dampening**. |

Both are written to the drive as soon as you change them (click **Save** to keep them), and again whenever the drive (re)connects (§6).

### Self Centering Speed – Pros and Cons

**Low (1–20):**
- Gentle, slow return to center but might have too much drag.
- Less abrupt snap-back when the pilot releases the controls.

**High (60–100):**
- At very high values, the control may overshoot center and oscillate briefly.

> **Note for Pitch and Rudder:** Without hydraulic power (§11) the centering speed is automatically set to `0`. The control then does not self-center: it stays where you leave it, as in the real aircraft. It is not locked; it moves against the Hydraulic Off Torque. The value is restored to your configured setting when hydraulic power comes back.

### Motor Response – Pros and Cons

Adjust to remove oscillation when you release the controls: the right value depends on the axis, so try both directions and keep the one that settles fastest without buzzing. Formerly called **Dampening**; a saved value carries over.

---

## 10. Axis Setup – Auto Pilot / Trim

Configures how the motor moves when following autopilot commands or trim changes. Changes here update the motor **live** while autopilot or a position test is active.

---

### Autopilot Override % *(Pitch and Roll only)*

| Default | Range |
|---|---|
| 5% | 1 – 100% |

When the autopilot is engaged, the motor actively holds the controls at the commanded position. If the pilot physically pushes against the control with enough force, the autopilot should disengage.

When the motor's measured external torque exceeds the Moving Torque plus this override value, the motor stops, the autopilot is disengaged via ProSim, and the control returns to center (Roll: to the current aileron trim position). The torque goes back to the normal feel for the control's position at once (eased over 0.3 s), since you are now flying it; when you let go, the control returns to center at the Self Centering Speed. (When the autopilot is turned off by its button or by ProSim, nobody is holding the control: that return uses Moving Torque and is checked against the drive's position until it lands within tolerance.)

**Low (1–10%):**
- ✅ Very light touch disengages autopilot.
- ❌ Any slight vibration or heavy hand can accidentally disengage it.

**High (30–100%):**
- ✅ Requires a deliberate, firm push to disengage — avoids accidental disconnects.
- ❌ The pilot must exert significant force before override triggers.
- ❌ If set too high the pilot may not be able to overcome it at all.

> **Tip:** Start around 25–35%. Increase gradually if false overrides occur during turbulence.

---

### Motor Max Speed

| Default | Range | Snap |
|---|---|---|
| 8 RPM | 1 – 50 RPM | Whole numbers only |

The maximum RPM the servo motor uses when moving to an autopilot target or trim position. The software ramp accelerates from 1 RPM up to this value.

**Center All** also uses this value as its top speed when the control starts far from center: each move toward center is a single motor command whose speed depends on the distance (5 RPM for short moves, up to this value for long ones). The final slow sweep through center is not affected.

**Low (1–14 RPM):**
- ✅ Smoother, slower movement
- ❌ Can fall behind the autopilot target or large trim changes, so the control may not reach an accurate position.

**Recommended (15–25 RPM):**
- ✅ Good balance of smoothness and tracking.

**High (26–50 RPM):**
- ✅ Fast tracking of large autopilot change commands.
- ❌ Abrupt movement; the acceleration ramp helps but fast RPM still feels less smooth.
- ❌ The motor may overshoot the target and oscillate if speed is much higher than needed.

---

### Moving Torque

| Default | Range |
|---|---|
| 20% | 0 – 100% |

The torque sent to the motor while it is actively moving — during autopilot tracking, the return to center after the autopilot disengages, centering, or a position test. This replaces the normal position-based torque (Min/Max Torque) for the duration of the movement.

Trim movement is the exception: it keeps the position-based torque, raised to Trim Torque near the trim position (see [Section 8](#8-axis-setup--torque-settings) and Trim Torque below).

**Low (0–15%):**
- ❌ Movement will not be as smooth
- ✅ Autopilot override will trip more easily.

**High (40–100%):**
- ✅ Motor holds its position firmly against any hand pressure during autopilot.
- ❌ Pushing against an engaged autopilot requires significant force.
- ❌ If set too high will be hard to override by hand.

---

### Trim Torque (Roll and Rudder)

| Default | Range |
|---|---|
| 4× Min Torque (never above Max Torque) | 0 – 100% |

The torque near the trim position while a trim move runs: it is what moves the control to the new trim position against its springs and friction, and holds it there. Until you change it, it follows 4× Min Torque.

**Too low:**
- ❌ Trim stops short of the trim position, especially far from center, or the control moves in jerks (sticks, then slips).

**Too high:**
- ❌ The control feels stiff around the trim position while trimming.

> **Tip:** Raise it if trim stops short of where it should be. With a very low Min Torque (for a light feel at center), set Trim Torque explicitly — around 7% works on the reference hardware.

**Trim traces (Roll and Rudder):** only with **Record diagnostic traces** on (Settings, off by default: recording costs torque update rate while a trace runs, so leave it off for flying; a change applies at the next start). Every trim is then recorded to `%APPDATA%\ACL-SIM-2\trim-traces\<date-time>-<axis>.csv`, from 2 seconds before it starts until 1.5 seconds after it ends: control position, the drive's commanded position, the trim position, the torque limit sent to the drive and the torque the drive actually puts out, for every encoder reading (the last 50 traces are kept). The main window log shows the state at the start of each trim, a **JUMP** line whenever the control moves against the trim direction or much faster than a trim moves it (with the torque values at that moment), and a one-line summary with the file name when the trace is saved.

**Other traces (all axes):** the same folder also gets a trace (also only with **Record diagnostic traces** on) whenever an axis's hydraulic power is lost or comes back (`<date-time>-<axis>-hydraulics.csv`, 12 seconds), and when the speed loop waits a long time before switching to proportional-only and when it switches (`<date-time>-<axis>-speed-loop.csv`, a few seconds each; never the whole wait, since a running trace slows the torque updates). Traces include the hydraulic power level and the speed loop mode (P / PI). They are meant for troubleshooting: send them along with the log when you report a problem.

---

### Motion Smoothing

| Default | Range |
|---|---|
| ~80% | 0 – 100% |

A low-pass filter applied to the incoming ProSim target position before the motor acts on it. Internally this maps inversely to `TargetFilterAlpha`: 0% smoothing → alpha=1.0 (no filter); 100% smoothing → alpha=0.0 (maximum filter).

Each loop iteration: `smoothed = alpha × raw + (1 − alpha) × previous`

**0% (no smoothing, alpha=1.0):**
- ✅ Instant reaction to any ProSim target change.
- ❌ Every tiny jitter or rapid oscillation in the ProSim data is sent directly to the motor.
- ❌ The control column can twitch or shake with noisy data.

**50–80% (recommended):**
- ✅ Balances responsiveness with stability — the motor follows trends without chasing noise.
- ✅ Autopilot corrections feel smooth and natural.

**90–100% (maximum smoothing, alpha near 0):**
- ✅ Eliminates virtually all noise; very fluid motion.
- ❌ Very slow to track large or rapid corrections — the motor lags significantly behind.
- ❌ At 100% the motor essentially does not move.

> **Tip:** 70–85% smoothing works well for most autopilot scenarios. Lower it if the motor is too slow to follow; raise it if the column is vibrating.

---

### How Often Can New Corrections Be Sent? (Min Motor Command Interval)

| Default | Range | Snap |
|---|---|---|
| 100 ms | 0 – 500 ms | 10 ms steps |

The minimum time between consecutive motor commands during autopilot tracking or position tests. The tracking loop runs every 100 ms internally, but this throttle further limits how often a new servo command is issued.

**Low (0–50 ms):**
- ✅ Very responsive — new targets are acted upon almost immediately.
- ❌ High command rate can flood the RS-485 bus and cause communication errors.
- ❌ Micro-corrections are sent constantly, which can cause the motor to vibrate or chatter.

**High (200–500 ms):**
- ✅ Far fewer commands; bus is quiet and less loaded.
- ✅ Smooths over very brief target changes.
- ❌ The motor may visibly lag behind rapid autopilot corrections.
- ❌ Trim movements feel delayed.

> **Tip:** 100 ms is a good default. Increase to 150–200 ms if you see RS-485 communication errors. Decrease to 50 ms only if you need faster tracking and have a reliable bus.

---

### Acceleration Ramp Time (Param1)

| Default | Range | Snap |
|---|---|---|
| 1000 ms | 50 – 3000 ms | 50 ms steps |

The time for the software RPM ramp to go from 1 RPM to the configured Motor Max Speed. Every new movement resets the ramp timer.

**Short (50–300 ms):**
- ✅ Motor reaches full speed quickly — snappy response.
- ❌ Combined with high RPM, the motor may overshoot frequently.

**Long (1000–3000 ms):**
- ✅ Smoother movement for small changes.
- ✅ Gradual, smooth acceleration.
- ✅ Reduces overshoot at the target position.
- ❌ The motor takes longer to reach its maximum commanded speed.

> **Tip:** 1000–1800 ms is realistic and smooth.

---

### Curve Smoothness (Param2)

| Default | Range | Snap |
|---|---|---|
| 300 ms | 0 – 1500 ms | 50 ms steps |

Controls the shape of the acceleration ramp. At 0 the ramp is purely linear. As Param2 increases toward its effective maximum (Param1 ÷ 2), the ramp transitions to a full smoothstep S-curve (`x² × (3 − 2x)`).

The blend ratio is `Param2 / (Param1 / 2)`, clamped to [0, 1].

> **Important:** Values above `Param1 / 2` are treated as the maximum S-curve. Setting Param2 > 1500 ms has no additional effect beyond what Param1 allows.

**Param2 = 0 (pure linear):**
- ✅ Predictable, constant rate of RPM increase.
- ❌ Slightly abrupt at the very start and end of each move.

**Param2 at mid-range (~Param1/4):**
- ✅ A natural blend — smooth start, linear middle, smooth end.
- ✅ Good all-around feel without overdoing the S-curve.

**Param2 at maximum (= Param1/2):**
- ✅ Fully S-curved ramp — the smoothest possible start and stop.
- ❌ The motor is at very low RPM for longer portions of the ramp; long moves feel slow.
- ❌ Short moves barely accelerate at all before decelerating.

> **Tip:** For a 1000 ms ramp (Param1), set Param2 to 200–400 ms for a subtle S-curve. Setting Param2 = 500 ms gives a full S-curve with that ramp time.

---

## 11. Axis Setup – Hydraulics

Simulates the effect of losing hydraulic pressure on the control loading. The full background (how the 737 is plumbed and why each axis behaves as it does) is in `HYDRAULICS.md`.

### Which systems power each axis

Each axis follows the systems that power its control in the 737NG, read from ProSim (system A and B pressures, the FLT CONTROL A/B switches, the standby rudder lights and the NOSE WHEEL STEERING switch):

| Axis | Has hydraulic power when |
|---|---|
| Pitch, Roll | System A **or** B has pressure, counting a system only while its FLT CONTROL switch is at ON |
| Rudder | The same, **or** the standby system feeds the rudder (STBY RUD ON lit, no standby low pressure) |
| Tiller | System A has pressure (system B with NOSE WHEEL STEERING at ALT) |

Losing one system therefore changes nothing: as in the aircraft, the other one keeps the feel normal.

The change is gradual and follows the hydraulic pressure on the lower display: full normal feel from 2700 psi, full Hydraulic Off Torque at 100 psi and below, and a mix in between (halfway at 1400 psi). ProSim's own pressure value moves much faster than the display, so the app moves it at the display's speed (about 5 s from full to none) and the control gets heavier as the display falls, also after a FLT CONTROL switch or the test button. Pitch and Rudder stop self-centering once the indicated pressure falls to 1400 psi, and center again above 1600 psi. Their centering speed follows the pressure: when power comes back a control left off center returns slowly at first, reaching the configured Self Centering Speed at full pressure (about 2 s).

### Without hydraulic power

- **Torque:** the Hydraulic Off Torque replaces the position-based torque (see below).
- **Pitch and Rudder do not self-center:** the centering speed goes to 0, so the column or pedals stay where you leave them, as in the real aircraft. They are not locked: you move them against the Hydraulic Off Torque.
- **Roll and Tiller** keep self-centering.
- **No trim** on Roll and Rudder (there is no aileron trim in manual reversion). When power comes back, the controls move to the current ProSim trim.
- **Autopilot disconnect on Pitch:** the column stays where the autopilot left it instead of returning to the trimmed center, and returns once power is back.

### Test Hydraulics Off

Click **Test Hydraulics Off** to make this axis behave as without hydraulic power (torque, self-centering and trim as above), without needing to change anything in ProSim. The button turns blue while active. Click **Done** to restore normal operation.

Use this to verify your **Hydraulic Off Torque** setting without flying a failure scenario.

### Hydraulic Off Torque

| Default | Range |
|---|---|
| 80% | 0 – 100% |

The fixed torque applied equally in both directions when the control has no hydraulic power. Normal position-based torque (Min/Max) is **completely replaced** by this value once the power is gone (with partial pressure, the two are mixed).

> **Pitch and Rudder:** without hydraulic power the self-centering speed is also set to 0, so the control stays where you leave it and this torque is the resistance you push against. The speed is automatically restored when hydraulic power comes back.

**Low (0–20%):**
- ✅ Control can still be moved against the resistance.
- ❌ If too low then won't feel like a real hydraulic failure; too easy to move.

**High (60–100%):**
- ✅ Very heavy feel — realistic simulation of manual reversion.
- ❌ At 100%, physically overpowering the control may be impossible to move and override.

---

## 12. Axis Setup – Position Movement Test

Allows you to manually drive the axis to any position to verify calibration and movement quality.

### Test / Done Button

Click **Test** to start position test mode. The autopilot tracking loop is suspended so the slider has full control. Click **Done** to stop and return the motor to its default state.

> During test mode, Moving Torque (not position-based torque) is active.

A motor command that fails during the test (for example a brief RS485 error) is logged and the test keeps following the slider. Closing the window ends the test.

### Target Slider

| Range |
|---|
| −100% (Full Left) … +100% (Full Right) |

Drag the slider to command the motor to any position in the axis travel range. The motor follows the slider in real time using the current Motor Max Speed and acceleration settings.

Use this to:
- Verify calibration by moving to ±100% and checking the physical end stops.
- Check that the **Motor Reversed** setting is correct (positive % should move the control right/back).
- Tune Motor Max Speed and ramp settings by observing the movement.

---

## 13. Axis Setup – Pitch Extras *(Pitch only)*

These settings are only available on the **Pitch** axis setup window.

---

### Airspeed Additional Torque (%)

| Default | Range |
|---|---|
| 10% | 1 – 50% |

An additional torque amount added on top of the normal position-based torque, scaling linearly with airspeed. At 0 IAS the addition is 0%; at 500 IAS the addition equals this full setting value.

The scaled addition is: `(IAS / 500) × AirspeedAdditionalTorquePercent` added to the current position torque.

This torque is **only applied** together with the position-based torque. It does not apply while the motor is moving the column (autopilot, centering, position test), and it fades out with the hydraulic power (none without hydraulics).

Updates are throttled to a maximum of once every 50 ms to avoid flooding the bus with rapid speed changes.

**Low (1–10%):**
- ✅ Subtle speed feedback — slightly heavier at cruise speed.
- ❌ Not very noticeable at low or medium airspeeds.

**High (30–50%):**
- ✅ Very pronounced airspeed feel — clearly heavier column at high speed, much lighter at slow speed or on the ground.
- ❌ At very high speeds combined with high Max Torque, the controls may feel extremely heavy.
- ❌ If set too high alongside high Max Torque, the sum may exceed 100% display scale and be clamped.

> **Tip:** 10–20% gives a realistic feel for a 737. ProSim IAS is read from the `SPEED_IAS` dataref and scaled from 0–500 knots.

---

### Stall Additional Torque (%)

| Default | Range |
|---|---|
| 30% | 30 – 120% |

When ProSim signals a stall condition, this percentage is **added** to the current position-based torque as a multiplier for 2 seconds:  
`stallAddition = baseTorque × (StallAdditionalTorquePercent / 100)`

After 2 seconds the stall torque fades and normal torque resumes.

**Low (30–50%):**
- ✅ A noticeable but manageable increase in stick force — warning without severe control penalty.
- ❌ Might not be felt clearly if base torque is already high.

**High (80–120%):**
- ✅ Dramatic stick-force increase during a stall — very effective warning cue.
- ❌ At 120% the controls can nearly double in effort; may be surprising or uncomfortable.
- ❌ If other torque settings are already high, combined values may exceed motor limits and be clamped at 300 (actual).

---

## 14. Axis Setup – Tiller Extras *(Tiller only)*

These settings are only available on the **Tiller** axis setup window.

### Turn Damping (%)

| Default | Range |
|---|---|
| 0% (off) | 0 – 100% |

Makes the tiller feel like it turns through a thick liquid: the faster you turn it, the harder it resists. It adds torque on top of the normal position-based torque, in proportion to how fast the tiller moves. Near full travel, each 1 of **Turn Damping** adds 1.6% of torque when the tiller moves one full side's travel (center to full left or right) per second: at Turn Damping 60, 96% at that speed (capped at 100%), and half that at half the speed. Holding the tiller still adds nothing. Formerly called **Friction**; a saved value carries over.

Turn Damping follows the position-based torque: it is lighter near center and full at full travel. At center it is the setting × Min Torque / Max Torque (with Min 5 and Max 15, a third). This keeps slow turns near center smooth: there the torque is low, and full-strength turn damping made the motor tick.

- **Turning away from center:** the whole speed is resisted.
- **Turning back toward center:** the motor already pulls the tiller toward center up to the **Self Centering Speed** (§9). Turn Damping only resists you turning it back faster than that. Releasing the tiller still returns it at the Self Centering Speed: lower that setting for a slower, heavier return.

The control's speed is measured from the encoder readings (about every 10 ms, smoothed over about 30 ms), and the torque follows on the next reading. Turn Damping rises at once when you turn faster but falls back slowly (over about 0.3 s) when you slow down or stop: a slow push is never perfectly steady, and damping that followed every small dip moved the low torque near center up and down, felt as vibration. When the tiller returns toward center, turn damping drops within a few hundredths of a second. Like the position-based torque, turn damping does not apply while the motor moves the tiller (centering, position test), and it fades out with the hydraulic power (none without hydraulics). The total is capped at 100% (300 actual).

**Low (up to about 30%):**
- ✅ Light damping; quick flicks feel heavier, slow turns feel normal.

**High (about 50–70%):**
- ✅ Strong "thick liquid" feel.
- ❌ Fast turns can reach the motor's full torque; the tiller can feel stiff.

> **Tip:** Changes apply right away (the "Adding now" line under the slider shows the turn damping torque being added as you turn the tiller; 0 when it stands still). Start around 40% and raise it until fast turns feel right; about 60% suits most.

---

## 15. Per-Axis Feature Summary

This table shows which settings and automatic behaviors are active for each axis.

| Feature | Pitch | Roll | Rudder | Tiller |
|---|:---:|:---:|:---:|:---:|
| Position Calibration | ✅ | ✅ | ✅ | ✅ |
| Min / Max Torque (position-based) | ✅ | ✅ | ✅ | ✅ |
| Self Centering Speed | ✅ | ✅ | ✅ | ✅ |
| Motor Response | ✅ | ✅ | ✅ | ✅ |
| Motor Reversed | ✅ | ✅ | ✅ | ✅ |
| Motor Max Speed (RPM) | ✅ | ✅ | ✅ | ✅ |
| Moving Torque | ✅ | ✅ | ✅ | ✅ |
| Motion Smoothing | ✅ | ✅ | ✅ | ✅ |
| Min Motor Command Interval | ✅ | ✅ | ✅ | ✅ |
| Acceleration Ramp (Param1 / Param2) | ✅ | ✅ | ✅ | ✅ |
| Hydraulics Off Torque | ✅ | ✅ | ✅ | ✅ |
| Position Movement Test | ✅ | ✅ | ✅ | ✅ |
| **Autopilot Override %** | ✅ | ✅ | ❌ | ❌ |
| **Autopilot Tracking Loop** | ✅ | ✅ | ❌ | ❌ |
| **Trim Movement** | ❌ | ✅ | ✅ | ❌ |
| **No self-centering without hydraulics** | ✅ | ❌ | ✅ | ❌ |
| **Hydraulic systems** | A, B | A, B | A, B, Standby | A (B on ALT) |
| **Airspeed Additional Torque** | ✅ | ❌ | ❌ | ❌ |
| **Stall Additional Torque** | ✅ | ❌ | ❌ | ❌ |
| **Turn Damping** | ❌ | ❌ | ❌ | ✅ |

### Pitch

- Full autopilot column movement driven by ProSim `B_PITCH_CMD` and elevator position.
- Without hydraulic power (A and B both lost) the column does not self-center (centering speed → 0): it stays where you leave it. Centering returns with the power.
- Torque increases progressively with airspeed (IAS 0–500 kts).
- Extra forward stick force for 2 seconds when ProSim reports a stall.
- Manual override detection: pushing the column against autopilot with enough force disengages AP in ProSim.

### Roll

- Full autopilot wheel movement driven by ProSim `B_ROLL_CMD` and aileron position.
- Trim changes from ProSim (`TrimAileron`) drive the wheel to the trimmed position when autopilot is off, at a steady pace that follows the trim (the move speed is matched to how fast the trim changes, and the drive's own smoothing blends the steps). Trim range: ProSim `0..9` maps to `0..50%` wheel travel.
- After **Center Controls** completes for roll, the current trim value is immediately re-applied using the new center as the base.
- Manual override detection works the same as Pitch. When the autopilot disengages, the wheel returns to the current aileron trim position (calibrated center when trim is 0).

### Rudder

- No autopilot tracking (rudder is not moved by the autopilot in ProSim-AR).
- Trim changes from ProSim (`TrimRudder`) drive the pedals to the trimmed position when autopilot is off. Trim range: ProSim `0..15` maps to `0..50%` rudder travel.
- After **Center Controls** completes for rudder, the current trim value is immediately re-applied.
- No Autopilot Override slider (not needed without AP tracking).
- Without hydraulic power (A, B and Standby all lost) the pedals do not self-center (centering speed → 0) and do not follow the rudder trim. The standby system keeps them powered when only A and B are lost.

### Tiller

- No autopilot tracking or trim.
- Self-centering and position-based torque operate normally.
- **Turn Damping** (§14) adds speed-dependent resistance (off by default).
- Hydraulics Off Torque applies when nose wheel steering loses its pressure (system A, or B with NOSE WHEEL STEERING at ALT); the tiller keeps self-centering.

---

## 16. Saving Settings

Click **Save** at the bottom of the Axis Setup window to persist all settings for that axis to disk. The window also shows a brief blue toast notification confirming the save.

> **Tip:** The **Save** button is always required to make changes permanent, even for settings that have live preview (Auto Pilot / Trim section). Closing the window without saving discards any unsaved changes.

If you change **RS485 IP** or **Driver ID**, Save reconnects the axis with the new settings (§6).

The calibration is saved by its **Done** step (§7); the centering gain learned by Center Controls is saved automatically.

If a save fails (for example the folder is read-only), the window shows "⚠ Settings could not be saved" with the reason and the log records it; nothing is lost from the window, so you can fix the cause and click Save again. The global Settings window shows an error message in the same case.

---

### Where Are Settings Stored?

All settings files are saved as **JSON** in the Windows roaming application data folder:

```
C:\Users\<YourUsername>\AppData\Roaming\ACL-SIM-2\
```

| File | Contents |
|---|---|
| `axis-Pitch-settings.json` | All Pitch axis settings |
| `axis-Roll-settings.json` | All Roll axis settings |
| `axis-Rudder-settings.json` | All Rudder axis settings |
| `axis-Tiller-settings.json` | All Tiller axis settings |
| `global-settings.json` | settings (simulator, ProSim IP, MSFS PC IP and port, auto-connect, auto-center) |

> **Quick access:** Press `Win + R`, type `%APPDATA%\ACL-SIM-2` and press Enter to open the folder directly in Windows Explorer.

These are plain JSON text files and can be opened in any text editor (e.g. Notepad). You can back them up, copy them to another machine, or restore a previous configuration by replacing the files before starting the application.

If a file cannot be read (for example after a bad manual edit), the log says "Could not read … using defaults" and that axis starts with default settings; the next Save overwrites the file. Keep a backup before editing the files by hand. Settings files from older versions load as before: renamed settings (**Dampening** → **Motor Response**, **Friction** → **Turn Damping**) carry over.

The same folder holds the `trim-traces` folder (§10).
