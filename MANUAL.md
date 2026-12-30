# ACL-SIM 2.0 – User Manual

> **Active Control Loading for Flight Simulator**
> AASD servo motors controlled over RS-485, with ProSim-AR 737 or MSFS + PMDG 737.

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

1. Download the latest release zip from [github.com/vitaltechsol/ACL-SIM-2/releases](https://github.com/vitaltechsol/ACL-SIM-2/releases/).
2. Extract it anywhere (e.g. `C:\ACL-SIM-2`).
3. Run `ACL-SIM-2.exe`.

No installer. Settings live in `%APPDATA%\ACL-SIM-2` and survive updates.

### Updating

Click **Settings**, then **Check for updates**. If GitHub has a newer version, ACL-SIM shows what is new and asks whether to install it. **Yes** downloads it, closes ACL-SIM (the motors stop), replaces its files and starts it again. **Not in flight.** Center the axes again after it.

- Your settings and logs are kept. If a file can't be replaced, the version you had is put back.
- ACL-SIM must be in a folder it may change (not under *Program Files*), on a PC with internet access.
- What was done is in `%APPDATA%\ACL-SIM-2\logs\update.log`.
- Version 2.1.0 and older as published on GitHub don't have this button: extract the new zip over them by hand.

---

## 2. Quick Start

1. Calibrate your controls in Windows and in ProSim (MSFS: in MSFS's controls, see §4).
2. Click **Settings**, choose the simulator, enter its IP, click **Save** (ACL-SIM restarts if you changed the simulator).
3. Click **Connect**.
4. Tick **Enabled** on an axis, click **Setup**, enter its **RS485 IP** and **Driver ID**.
5. Click **Calibrate** and follow the steps on screen (§7).
6. Check the other settings and click **Save**. Repeat for each axis.
7. Click **Center All**. You're ready to fly.

> **Tip:** Turn on **Auto connect** and **Auto center axis on startup** in Settings. The axes must be centered after every restart.

---

## 3. Main Window

One card per axis: **Pitch**, **Roll**, **Rudder**, **Tiller**.

| Element | What it does |
|---|---|
| **Settings** | Opens the global settings (§4). |
| **Center All** | Centers every enabled axis. The simulator is paused meanwhile (MSFS: the aircraft is frozen instead). Keep hands off for the few seconds it takes; each card shows a *Finding center* banner. |
| **Connect** | Connects to (or disconnects from) the simulator. |
| **Enabled** | Turns an axis on or off. Off stops its motor and closes its connection. Saved at once. |
| **Setup** | Opens that axis's setup window (not while the axis is centering). |
| **SIM** marker | The axis sends its own position to the simulator (§7). |
| **NOT CENTERED** | Amber tag by the axis name: click **Center All**. Until an axis is centered, trim and the return to trim after the autopilot don't work, and the position sent to the simulator may be off (§7). **NOT CALIBRATED**: Center All skips the axis; calibrate it in Setup (§7). |
| **Limit max angle** | Rudder and Tiller: how far the control turns the nose wheel (see below). |
| **Encoder / bar** | Position from center (0 = center). |
| **Torque** | Torque sent to the motor (0–100), and % from center. Pitch also shows the torque added by the airspeed at this position, and the airspeed received. |
| **Dots** | **RS485** green = drive connected. **Hydraulics** green = this control has hydraulic power (§11). **Autopilot** green = engaged on this axis. **Moving** orange = the motor is moving the control. |
| **Log** | Connections, centering, warnings and errors. Each run is also written to `%APPDATA%\ACL-SIM-2\logs\` (last 20 runs kept). |

### Limit Max Angle *(Rudder and Tiller)*

Sets the nose wheel angle at full pedal or tiller travel. The whole travel is scaled to it: with 7.5°, full pedal gives 7.5° and half pedal 3.75°.

| | Default | Range |
|---|---|---|
| **Rudder** | Off, 7.5° | 5–90° |
| **Tiller** | Off, 78° | 5–90° |

- Works with the axis **disabled**, and with ProSim or MSFS selected. Changes are saved and applied at once (press Enter in the box).
- Only the nose wheel in MSFS is limited. The controls still send their full range, so the lower display and the rudder are not affected.
- **Wheel** is the nose wheel's real angle in MSFS. Pedals and tiller add up, to at most the higher of the two limits.
- An angle above what the aircraft can do changes nothing (the ProSim 737 turns its wheel 78°).
- Pedals pushed one way and the tiller turned the other can give less than the scaled angle.

It talks to MSFS directly (SimConnect), at the **ProSim IP** when ProSim is selected. **MSFS not connected** on the card: is MSFS running there? On another PC it also needs the `SimConnect.xml` entry and the open port in §4 (step 2).

> **Use one steering limit only.** If another program limits the steering too, the two work against each other; the log warns about it.
>
> Turning the limit off, or closing ACL-SIM, gives the nose wheel its full angle back. If the connection to MSFS is lost just then, ACL-SIM keeps trying while it runs (the log says so). If ACL-SIM is ended by force, or closed without a connection, the wheel can stay limited: start it again with the limit on, wait until **Wheel** shows, and turn the limit off.

---

## 4. Global Settings

| Setting | Default | What it does |
|---|---|---|
| **Simulator** | ProSim-AR 737 | **ProSim-AR 737** or **MSFS + PMDG 737** (see below). **Save** with another simulator restarts ACL-SIM: center the axes again after it. |
| **ProSim IP** | `127.0.0.1` | PC running ProSim (`127.0.0.1` = this PC). |
| **MSFS PC IP / port** | `127.0.0.1` / `500` | PC running MSFS; the port only matters for another PC. *Limit max angle* (§3) uses this port with ProSim too. |
| **Auto connect** | Off | Connects to the simulator at startup. |
| **Auto center on startup** | Off | Runs Center All once the simulator and every drive answer (waits up to 30 s, then centers the axes that are ready). |
| **Record diagnostic traces** | Off | Saves detailed traces for troubleshooting (§10). Leave off for flying. Applies after a restart. |
| **Check for updates** | | Looks for a newer version and installs it if you want (§1). |

> **Warning:** if the simulator is still loading, auto-center can center wrongly. Use **Center All** by hand if that happens.

### MSFS + PMDG 737 (without ProSim)

ACL-SIM can work with MSFS 2020/2024 and the PMDG 737 directly, on the same PC or another one. Motors and axis settings are the same as with ProSim.

**On the MSFS PC:**

1. Add to `737NG3_Options.ini` (PMDG 737 `work` folder), then restart MSFS:
   ```ini
   [SDK]
   EnableDataBroadcast=1
   ```
   Without it there is no autopilot, hydraulics or AP disconnect (the log says "No PMDG 737 data").
2. **Only if ACL-SIM runs on another PC:** with MSFS closed, add this inside `<SimBase.Document>` in its `SimConnect.xml`
   (MSFS 2024 Store: `%LOCALAPPDATA%\Packages\Microsoft.Limitless_8wekyb3d8bbwe\LocalCache`, Steam: `%APPDATA%\Microsoft Flight Simulator 2024`;
   MSFS 2020 Store: `%LOCALAPPDATA%\Packages\Microsoft.FlightSimulator_8wekyb3d8bbwe\LocalCache`, Steam: `%APPDATA%\Microsoft Flight Simulator`):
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
   and open the port (PowerShell as Administrator):
   `netsh advfirewall firewall add rule name="SimConnect 500" dir=in action=allow protocol=TCP localport=500`
**In ACL-SIM:** Settings → **MSFS + PMDG 737**, enter the MSFS PC IP, Save (ACL-SIM restarts), Connect.

**Differences from ProSim:**

- **No aileron / rudder trim.** The PMDG doesn't publish its trim, so the controls don't move with it (the trim still works in the sim). Set aileron trim to 0 before centering Roll.
- **Autopilot disconnect** presses the yoke AP disconnect button; if the AP stays on, it uses the MCP disengage bar. Raise the bar before engaging the AP again (the log says so).
- **Centering freezes the aircraft** instead of pausing. If MSFS stays paused (a menu is open), nothing is centered: close the menu and try again. Axes with *Send position to simulator* on don't need this: with only those, MSFS can stay paused.

---

## 5. Axis Setup – How to Open

Tick **Enabled** on the axis card, then click **Setup**. Each axis has its own window; you can open several.

> Many sliders act on the motor right away. Click **Save** to keep them.

---

## 6. Axis Setup – Connection

| Setting | What it does |
|---|---|
| **RS485 IP** | IP of the RS-485 to Ethernet gateway for this axis. |
| **Driver ID** | Modbus address of the drive, 1–10, unique on the bus. Typically Pitch 1, Roll 2, Rudder 3, Tiller 4. |
| **Motor Reversed** | Flips the motor direction. Calibration turns it on for you if needed. |

Changing the IP or Driver ID and clicking **Save** reconnects the axis (not while its autopilot is engaged).

---

## 7. Axis Setup – Position Calibration

Tells ACL-SIM where center and the two ends are. Do it once per axis.

### Calibration Procedure

Click **Calibrate**. The torque drops to 0 so you can move the control freely. Then follow the steps; the text next to the buttons says what to do.

| Step | Do this |
|---|---|
| **1** | Hold the control at center, click **Set Center**. |
| **2** | Move it fully left (Pitch: forward), click **Set Full Left**. |
| **3** | Move it fully right (Pitch: back), click **Set Full Right**. |
| **4** | Bring it back to center until the **CENTER** lamp turns green, click **Done**, then let go. The controls will move. |

**Lamps** (LEFT / CENTER / RIGHT, Pitch: FWD / CENTER / AFT, and HANDS OFF):

| Lamp | Meaning |
|---|---|
| Light blue, pulsing | Move the control here now. |
| Grey | Already recorded. |
| Green | The control is there. |
| HANDS OFF amber | It will move when you click Done. |
| HANDS OFF red | The motor is moving it: don't touch. |

**After Done** (keep hands off; the window says what the motor is doing):

1. The calibration is saved. A reversed motor is detected and fixed.
2. **Finding ideal moving torque:** the motor tries increasing torques until it moves the control smoothly over its travel, adds 15 %, and saves it as **Moving Torque** (§10). About 30 seconds.
3. The axis is centered (§3, Center All).

Until an axis is calibrated, **Center All** skips it and the window says *This axis needs calibrating*.

### Send Position to Simulator

Normally the simulator reads each control from its own sensor. With **Send position to simulator** on (switch at the top of Position Calibration), ACL-SIM sends the position from the motor's encoder instead, which is more precise. New installations have it on.

- **Remove the control's own input from the simulator** (ProSim: that control's analog input; MSFS: unbind the axis), or both will move it.
- Nothing is sent until the axis has been centered after each start.
- **If centering fails** (or is cancelled or refused), the position is sent anyway, as the card shows it, so the control still works. It can be off: a control at rest may not read as centered. **NOT CENTERED** stays on until a centering succeeds. An axis whose travel was never calibrated sends nothing.
- The calibration then has two more steps:

| Step | What happens |
|---|---|
| **The motor** (hands off) | After finding the Moving Torque, the motor finds both mechanical stops and parks the control at center. |
| **By hand** | Move the control to both ends as in flight. Each end's lamp turns green at 95 % of the end you set. Click **Accept Range**: an end you didn't quite reach is moved in to where you got. |

With this on, **Center All** finds center from the left (Pitch: forward) stop, so keep hands off while it runs: a hand stopping the control early gives a wrong center. If a stop isn't where calibration expects, the axis is not centered and the log says why: calibrate again.

---

## 8. Axis Setup – Torque Settings

How heavy the control feels. 0–100 scale; changes apply right away.

| Setting | Default | What it does |
|---|---|---|
| **Min Torque** | 5 | Resistance at center. |
| **Max Torque** | 30 | Resistance at full deflection. In between it rises evenly; on Pitch, Roll and Rudder it follows the 737's measured force curves (Pitch and Rudder: steep just off center, then gentler; Roll: close to even). |

> **Tip:** Min 5–15 and Max 25–50 feel realistic. The gap between them sets how much the feel changes across the travel. On Pitch, a Min of about 12 % of Max matches the aircraft (4 and 30, for example).

**While trimming** (Roll, Rudder), the feel is centered on the trimmed position, and the torque rises briefly so the motor can move the control there. It fades back half a second after the trim stops, so you can take the control right away.

---

## 9. Axis Setup – Self Centering / Movement

| Setting | Default | What it does | Lower | Higher |
|---|---|---|---|---|
| **Self Centering Speed** | 50 | How fast the control returns to center when released. | Gentle, may drag. | Snappy; very high may overshoot. |
| **Motor Response** | 10 | How quickly the motor reacts. | Softer. | Sharper; too high buzzes. |

Adjust **Motor Response** until the control settles quickly without buzzing when released.

> **Pitch and Rudder** don't self-center without hydraulic power (§11): they stay where you leave them, as in the aircraft.

---

## 10. Axis Setup – Auto Pilot / Trim

How the motor moves the control for the autopilot and trim. Changes apply live.

| Setting | Default | What it does | Tip |
|---|---|---|---|
| **Autopilot Override** *(Pitch, Roll)* | 5 % | How hard you must push against the autopilot to disengage it. | Start at 25–35 %; raise it if turbulence disengages it. |
| **Motor Max Speed** | 8 RPM | Top speed for autopilot, trim and centering moves. | 15–25 RPM. Lower is smoother but can lag; higher can overshoot. |
| **Moving Torque** | 20 % | Torque while the motor moves the control (autopilot, centering, test). Set by calibration. | Too low: rough movement. Too high: hard to override. |
| **Trim Torque** *(Roll, Rudder)* | 4× Min Torque | Torque that moves the control to a new trim position. | Raise it if trim stops short. About 7 % with a very low Min Torque. |
| **Motion Smoothing** | ~80 % | Filters the autopilot target. | 70–85 %. Lower if it lags, higher if it shakes. |
| **Min Motor Command Interval** | 100 ms | Minimum time between autopilot commands. | Raise to 150–200 ms if you see RS-485 errors. |
| **Acceleration Ramp (Param1)** | 1000 ms | Time to reach full speed. | 1000–1800 ms is smooth. |
| **Curve Smoothness (Param2)** | 300 ms | Rounds the start and end of each move (max effect at half of Param1). | 200–400 ms. |

**Autopilot override:** when you push past the threshold, the autopilot disengages, the motor switches off and on again (you may feel the resistance drop for a moment), the feel returns to normal, and the control returns to center (Roll: to the aileron trim) when you let go.

**Autopilot off without pushing** (disconnect button or simulator): the motor returns the control gently to center, in about 2 seconds. Take the control during that return and the feel goes back to normal within about a second.

**Diagnostic traces:** with *Record diagnostic traces* on (§4), trims, hydraulic changes, speed loop changes, autopilot overrides and returns to center are recorded to `%APPDATA%\ACL-SIM-2\trim-traces\`. Send them with the log when reporting a problem.

---

## 11. Axis Setup – Hydraulics

Each axis follows the 737 systems that power its control (details in `HYDRAULICS.md`):

| Axis | Powered when |
|---|---|
| Pitch, Roll | System A **or** B has pressure (its FLT CONTROL switch at ON) |
| Rudder | The same, **or** the standby system feeds the rudder |
| Tiller | System A (B with NOSE WHEEL STEERING at ALT) |

Losing one system changes nothing. The feel follows the pressure on the lower display, gradually.

**Without power:**

- The control gets heavy: **Hydraulic Off Torque** replaces the normal feel.
- Pitch and Rudder don't self-center; Roll and Tiller still do.
- No trim on Roll and Rudder; it catches up when power returns.

| Setting | Default | What it does |
|---|---|---|
| **Hydraulic Off Torque** | 80 % | Resistance with no hydraulic power. On Roll this is the value at full deflection; it falls to 57 % of it at center, as measured on the 737 in manual reversion. The 737's wheel is then about 2.5 times heavier at full deflection than with hydraulics (7 times at center), so set it well above Max Torque. Raise it in small steps: a high motor torque held for some seconds can trip the drive's overload alarm. Too low feels unrealistic; 100 % may be impossible to move. |

**Test Hydraulics Off** makes the axis act as unpowered without touching the simulator. Click **Done** to end it.

---

## 12. Axis Setup – Position Movement Test

Click **Test**, then drag the slider (−100 % … +100 %) to move the control anywhere. Use it to check calibration, the motor direction (positive should move right/back), and speed settings. Uses Moving Torque. Click **Done** to stop; closing the window also stops it.

---

## 13. Axis Setup – Pitch Extras *(Pitch only)*

| Setting | Default | What it does | Tip |
|---|---|---|---|
| **Airspeed Additional Torque** | 10 % | Makes the column stiffer as airspeed rises: nothing at center, rising evenly to the full value at full deflection. It grows with the square of the speed: about a fifth at 150 kt, half at 250 kt, all of it from 340 kt. | Up to 100 %. Raise it until the column feels right at cruise speed. The main window shows the torque being added and the airspeed received ("+4.0% at 250 kt"). |
| **Stall Additional Torque** | 200 % | Extra force against pulling the column back while the simulator's stick shaker runs, as the 737's stall feel does. None at center, rising to this share of the full-aft force at full aft. None pushing forward. It comes in over half a second and fades over one second after the shaker stops or the simulator connection is lost. | The 737 raises the feel pressure four times, which makes the column about 2.5 to 3.5 times as heavy (part of the force is springs): 150–250 %. Lower it if the column gets too heavy. |

Both only add to the normal feel: not while the motor moves the column, and not without hydraulic power.

---

## 14. Axis Setup – Tiller Extras *(Tiller only)*

| Setting | Default | What it does |
|---|---|---|
| **Turn Damping** | 0 (off) | The faster you turn the tiller, the more it resists, like turning through thick liquid. Lighter near center. |

> **Tip:** Start around 40 % and raise it until fast turns feel right; about 60 % suits most. The line under the slider shows the damping added as you turn.

---

## 15. Per-Axis Feature Summary

| Feature | Pitch | Roll | Rudder | Tiller |
|---|:---:|:---:|:---:|:---:|
| Calibration, torque, self centering, motor settings | ✅ | ✅ | ✅ | ✅ |
| Moving Torque, motion settings, position test | ✅ | ✅ | ✅ | ✅ |
| Hydraulic Off Torque | ✅ | ✅ | ✅ | ✅ |
| Autopilot tracking and override | ✅ | ✅ | ❌ | ❌ |
| Trim movement | ❌ | ✅ | ✅ | ❌ |
| No self-centering without hydraulics | ✅ | ❌ | ✅ | ❌ |
| Hydraulic systems | A, B | A, B | A, B, Standby | A (B on ALT) |
| Airspeed and stall torque | ✅ | ❌ | ❌ | ❌ |
| Turn Damping | ❌ | ❌ | ❌ | ✅ |
| Limit max angle (nose wheel) | ❌ | ❌ | ✅ | ✅ |

Trim range: Roll 0–9 and Rudder 0–15 in the simulator move the control up to 50 % of its travel.

---

## 16. Saving Settings

Click **Save** in the Axis Setup window to keep your changes; closing without saving discards them. Calibration (§7) and the Moving Torque it finds are saved on their own.

If saving fails (e.g. a read-only folder), the window says so; fix the cause and save again.

### Where Are Settings Stored?

`%APPDATA%\ACL-SIM-2\` (press `Win + R`, type it, press Enter):

| File | Contents |
|---|---|
| `axis-<Axis>-settings.json` | One per axis |
| `global-settings.json` | Simulator, IPs, auto connect / center, traces, limit max angle |

They are plain text: back them up or copy them to another PC. A file that can't be read is logged and replaced by defaults at the next Save. Settings from older versions carry over.
