# Hydraulics and the control loading

How the 737NG's hydraulic systems affect what the pilot feels on each control, and the rules ACL-SIM-2 follows to reproduce it. The code is `Models/HydraulicsMath.cs` (the rules), `Axis.ComputeTorque` (torque) and `AxisManager.RefreshHydraulics` (applying them). User-facing settings are in `MANUAL.md` §11.

## 1. The real aircraft

### Which system powers which control

| Control | Normal power | One system lost | A and B both lost | Where the feel comes from |
|---|---|---|---|---|
| **Elevator (Pitch)** | A and B | Normal | Manual reversion: cables move the elevator, helped by its tabs. Heavy. | Elevator feel computer (airspeed + stabilizer position), using **the higher of A and B**, plus centering springs. |
| **Ailerons (Roll)** | A and B | Normal | Manual reversion: heavy (friction and air loads). No aileron trim. | Feel and centering unit (springs). Aileron trim moves it. |
| **Rudder** | A and B (main actuator), **Standby** (standby actuator) | Normal | Standby system powers the rudder (automatically, or with FLT CONTROL at STBY RUD). No manual reversion. | Feel and centering unit (springs). Rudder trim moves it. |
| **Nose wheel (Tiller)** | **A** (B with NOSE WHEEL STEERING at ALT, on the ground) | Losing A loses steering unless ALT is selected | No steering | Not hydraulic |

- **Losing one system changes almost nothing in the cockpit.** The feel computer takes the higher of A and B, so the only sign is the FEEL DIFF PRESS light.
- A **FLT CONTROL** switch at OFF or STBY RUD shuts its system off from the ailerons, elevator and rudder even while the pumps run.
- Normal pressure is about 3000 psi (about 2700 on the electric pumps only). The pump LOW PRESSURE lights come on near 1300 psi.

### What the pilot feels without hydraulic power

- **Pitch: the column does not self-center.** It stays where the pilot leaves it, heavy to move. This is the behavior of the real aircraft as the project knows it. A forum report agrees (parked with all hydraulics off, the column "just kind of flops around with no loading"); one training deck says the opposite (springs hold it neutral). We follow the first.
- **Rudder: the pedals do not self-center either.** A 737NG maintenance note on a pilot write-up: *"rudder pedals with no hydr. pressure has a false travel of approx 10 cm. No centering feeling."* The three override springs on the rudder input shaft (two for the main actuator, one for the standby) give way at about 55 lbf, which gives a dead band of about 9 cm of pedal travel in both directions, then a firm wall. The rudder only loses power when A, B **and** Standby are all low, so in practice on the ground with everything off, or after a triple failure.
- **Roll: not known.** The ailerons reach their actuators through similar spring overrides, so the wheel may also stop centering, but no source says so.
- **Tiller:** steering is lost; nothing found on how the tiller feels.

## 2. What the software does

### Inputs from ProSim

| ProSim name | Meaning |
|---|---|
| `aircraft.hydraulics.sysA.pressure` | System A pressure (psi) |
| `aircraft.hydraulics.sysB.pressure` | System B pressure (psi) |
| `system.switches.S_OH_FLT_CTRL_A` / `_B` | FLT CONTROL A / B: 0 Off, 1 Stby Rud, 2 On |
| `system.indicators.I_OH_STDBY_RUD_ON` | STBY RUD ON light: the standby system feeds the rudder |
| `system.indicators.I_OH_HYD_STBY_LOW_PRESS` | Standby LOW PRESSURE light |
| `system.switches.S_MIP_NOSEWHEEL_STEERING` | Nose wheel steering: 0 Normal (A), 1 Alternate (B) |

These replace `system.gates.B_HYDRAULICS_AVAILABLE`, a single yes/no for the whole aircraft (ProSim counts hydraulics as available above only 250 psi).

### Inputs from MSFS + PMDG 737

The same values, from the PMDG 737's SimConnect data (`PMDG_NG3_Data`, `MsfsPmdgState`), so the rules below apply unchanged. MSFS's own `HYDRAULIC PRESSURE` does not follow the PMDG (it stayed at ~2600 psi with all pumps off).

| PMDG value | Meaning |
|---|---|
| bytes 686 / 688 (`reserved`, undocumented) | System A / B pressure (psi): matched the lower display (pumps off, FLT CONTROL OFF) |
| `FCTL_FltControl_Sw[0]` / `[1]` | FLT CONTROL A / B: PMDG codes 0 STBY RUD, 1 OFF, 2 ON, turned into ProSim's 0 OFF, 1 STBY RUD, 2 ON |
| `FCTL_annunLOW_STBY_RUD_ON` | STBY RUD ON light |
| `FCTL_annunLOW_PRESSURE` | Standby LOW PRESSURE light |
| `MAIN_NoseWheelSteeringSwNORM` | Nose wheel steering: true NORM (A), false ALT (B) |

The pressures are undocumented and a PMDG update could move them. A value above 3500 psi, or one that disagrees with its FLT CONTROL LOW PRESSURE light for 3 s while the switch is ON (light on above 2500 psi, or off below 500 psi; the light changes near 1200 psi), makes the app log it once and use the lights from then on: 0 psi with the light on, 3000 psi otherwise. The torque still changes at the display's speed. PMDG also has the standby pressure (byte 690) and the pressure after each FLT CONTROL valve (692 / 694); the app does not use them yet.

### PMDG 777 (planned)

Not supported yet: its data has to be mapped with `Tools/MsfsProbe` first. The 777 is fly-by-wire with three systems (Left, Center, Right), no FLT CONTROL switches and no standby rudder. Its column, wheel and pedals get their feel from feel units and springs, not from the hydraulic systems: losing hydraulics stops the surfaces but does not change the feel. Decision (the realistic option):

| Axis | 777 |
|---|---|
| Pitch, Roll, Rudder | always fully powered, whatever the hydraulics: normal feel, self-centering and trim stay |
| Tiller | Center system (nose wheel steering; to be confirmed for the PMDG) |

The 777 profile (`IPmdgAircraft`) reports this through the same readings as the 737, so `HydraulicsMath` is unchanged: Pressure A = the Center system's pressure (or, without a pressure value, 3000 / 0 psi from its pressure light), Pressure B = 3000 psi always, FLT CONTROL A and B at ON, no standby, nose wheel steering at NORM. Pitch, Roll and Rudder then always see 3000 psi (B), and the Tiller follows Center (A). Still to find with the probe: whether the PMDG 777 data has system pressures or only pump switches and lights, and which system its nose wheel steering uses.

### Supply pressure per axis (`HydraulicsMath.SupplyPressure`)

| Axis | Supply pressure |
|---|---|
| Pitch, Roll | higher of A and B, each counted only with its FLT CONTROL switch at ON |
| Rudder | the same, or 2700 psi while STBY RUD ON is lit and the standby LOW PRESSURE light is not |
| Tiller | A; B with NOSE WHEEL STEERING at ALT |

ProSim has no standby pressure value, so the standby system is read from its two lights. A lights test lights both, which reads as "standby running but low", so no standby power.

### From pressure to feel

1. **Power level** 0..1 (`PowerLevel`): 0 at 100 psi and below (ProSim leaves about 40 psi on a system with its pumps off), 1 at 2700 psi and above (the electric pumps alone), linear in between (halfway at 1400 psi). Before ProSim has sent both pressures the axes count as fully powered.
2. **Indicated pressure** (`Axis.SetHydraulicPower`, `HydraulicsMath.IndicatedPsiPerSecond`): the axes follow the pressure as the lower display shows it, not ProSim's value, which moves much faster (recorded: 2990 → 1280 psi in 0.7 s with the pumps off, 50 → 2700 psi in 2.1 s with them on; the display takes about 6 s each way). The level moves toward the new value at 500 psi/s, 5.2 s from full to none, so the torque changes as the display does, and never steps (a torque step makes the drive release the effort it holds: creep the wrong way, then lunge). Pressure flicker under about 50 psi does not restart the ramp.
3. **Torque** (`Axis.ComputeTorque`): `level × normal feel + (1 − level) × Hydraulic Off Torque`. On Roll, Hydraulic Off Torque is the value at full travel and falls to 57 % of it at center (`FeelCurveConfig.AileronManualReversion737`: 33.1 lb at center, 58.3 lb at 105°; with hydraulics 4.5 and 23.3 lb). Normal feel is the usual position-based torque with trim assist, airspeed and stall. Moving Torque (autopilot, centering, position test) and calibration still come first.
4. **Powered or not** (`Axis.HydraulicsOn`, `HydraulicsMath.Powered`): decided from the indicated level (checked every 50 ms while it moves, `AxisManager.FollowHydraulicRamp`), with hysteresis. A powered axis goes unpowered when the indicated pressure falls to 1400 psi (about 2.6 s after the pumps go off) and back at 1600 psi. This drives:
   - **Self-centering (Pitch, Rudder):** unpowered, the drive's speed limit (Pn051, written as "Self Centering Speed") goes to 0, so the control stays where the pilot leaves it, resisting with Hydraulic Off Torque. When power comes back the speed rises with the indicated pressure (`HydraulicsMath.CenteringSpeedFraction`, only on the way up): almost nothing at 1600 psi, rising as a square to the configured speed at full power (about 2.2 s), so a control left far off center comes back gently instead of snapping back (measured before: 2000 encoder units in 50 ms). It is kept at the configured value while Center Controls or the position test run. Roll and Tiller keep self-centering.
   - **Trim (Roll, Rudder):** ignored while unpowered (no aileron trim in manual reversion; pedals that do not center do not follow the rudder trim). The latest ProSim trim is applied when power returns.
   - **Return to trim after the autopilot (Pitch):** skipped while the column cannot self-center (it stays where the autopilot left it) and done once power returns.
   - **Speed loop:** PI while unpowered, so the integral keeps a non-centering control where it is (P only would let it creep under a light push).
   - **Status dot** on the main window, per axis.
5. **Test Hydraulics Off** (setup window) forces level 0 for that axis through the same path.

### Simplifications and open points

- **Rudder dead band not modeled:** unpowered pedals get Hydraulic Off Torque everywhere, not light travel for about ±4.5 cm and then a wall.
- **Roll** keeps self-centering when unpowered (not known for the real aircraft).
- **Tiller** gets Hydraulic Off Torque without steering pressure. That is a sim choice: the tiller's feel does not come from hydraulics.
- **Manual reversion feel does not change with airspeed** (Pitch: a fixed torque; Roll: rises with the wheel angle, measured on the ground). In the aircraft it grows with airspeed (real air loads); here the airspeed share fades out with the hydraulic level.
- The 100/2700 psi band, the 1400/1600 psi powered edge and the 500 psi/s indicated speed are constants in `HydraulicsMath`, not settings.

## 3. Sources

Mostly training notes, forums and one maintenance note, not Boeing documents. The rudder pedal forces with hydraulics come from Boeing (AMM 27-21-00 and a pedal force graph, `FeelCurveConfig.Rudder737`); that test does not cover unpowered pedals.

- [B737 NG flight controls (SlideShare)](https://www.slideshare.net/slideshow/b737-ng-flight-controls/26849036)
- [737NG flight controls notes (Scribd)](https://www.scribd.com/document/408999545/ASDF)
- [Unpressurized rudder feels like it has false travel and no centering, 737-6/7/8/900 (sjap.nl)](https://www.sjap.nl/unpressurized-rudder-feels-like-it-has-false-travel-and-no-centering-737-678900/)
- [FAA AD on the 737-600/700/800/900 rudder feel and centering unit](https://www.federalregister.gov/documents/2002/08/16/02-20513/airworthiness-directives-boeing-model-737-600--700--700c--800-and--900-series-airplanes)
- [737 MAX FCOM excerpt: nose wheel steering](https://manualshive.com/en/manual/gol/737-8/2239148?page=1763)
- [PPRuNe: 737NG flight controls](https://www.pprune.org/tech-log/529715-737ng-flight-controls.html)
- ProSim dataref names: the live SDK list of the ProSim server (`http://<prosim>:8080/sdk`).
