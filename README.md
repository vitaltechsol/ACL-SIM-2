# ACL-SIM 2.0
 Active Control Loading for Flight Simulator.

In a flight simulator, the Active Control Loading system (ACL) provides forces on the control column (and other axes), equivalent to those that would occur in a real aircraft and thus simulates the necessary haptic feedback for the pilot.

This software enables you to build your own ACL system using affordable hardware and free software.
<img width="887" height="560" alt="image" src="https://github.com/user-attachments/assets/1a772642-ff7f-4541-b737-fa3f650c0f5d" />

## Software Required:
One of:
- [ProSim 737](https://homesim.aero/products/prosim737/) with Microsoft Flight Simulator 2020, 2024 or P3D v4+
- Microsoft Flight Simulator 2024 (or 2020) with the PMDG 737, on this PC or another one on the network (SimConnect; see the manual, §4). Not supported or implemented with it: aileron and rudder trim (the PMDG does not publish them; the trim still works in the sim, but the wheel and pedals do not move with it).

## Hardware Required (1 per axis):
- AC Servo Motor (Nema 34, 750 watts AC motors) 90ST-M02430 Motor. Also 80ST-M02430 or 60ST-M01330 could work
- AASD-15A Servo Driver with RS482/RS485 support (By default not included) 

- [Ethernet RS485 Controller](https://www.amazon.com/dp/B09MBW9WFL?ref_=ppx_hzsearch_conn_dt_b_fed_asin_title_1) 

## Hardware Manual
- [View Manual](https://docs.google.com/document/d/1OZCoD0gJwy6FVb6QmBKL6L0vCG27Hsr1-_H7w8xsUco/edit?usp=sharing)

## Software Manual (2.2.0)
- [View Manual](https://github.com/vitaltechsol/ACL-SIM-2/blob/master/MANUAL.md)

## Features 
 
| Axis        | Feature                                                                                  |
| ----------- | ---------------------------------------------------------------------------------------- |
| All Axes    |                                                                                          |
|             | Center calibration when starting the sim (gentle torque ramp, slow sweep through center) |
|             | Works with ProSim 737, or MSFS with the PMDG 737 (same PC or another one)                |
|             | Load follows the control right away (torque updated every 10 ms)                         |
|             | Load changes gradually with the indicated hydraulic pressure                             |
|             | Step-by-step calibration; Done saves, detects a reversed motor and centers the axis      |
|             | Calibration finds the Moving Torque by itself                                            |
|             | Sends the control position to the simulator from the motor encoder (no sensor needed)    |
| Pitch Axis  |                                                                                          |
|             | Hydraulics: system A or B (each counted only with its FLT CONTROL switch at ON)          |
|             | Self-centering                                                                           |
|             | Load increases as the control moves away                                                 |
|             | Load increases when hydraulics are not available                                         |
|             | Load follows the 737's measured column force                                             |
|             | Load increases with airspeed (nothing at center, full from 340 kt)                       |
|             | Stall feel: resists pulling back while the stick shaker runs                             |
|             | Autopilot moves control column                                                           |
|             | Autopilot disengage override by moving the control                                       |
|             | Normal feel at once after an autopilot override                                          |
|             | Gentle return to center when the autopilot disconnects                                   |
|             | No self-centering with hydraulics off (column stays where it is left)                    |
| Roll Axis   |                                                                                          |
|             | Hydraulics: system A or B (each counted only with its FLT CONTROL switch at ON)          |
|             | Self-centering                                                                           |
|             | Load increases as the control moves away                                                 |
|             | Load follows the 737's measured wheel force                                              |
|             | Heavier wheel without hydraulics, as in manual reversion                                 |
|             | Autopilot moves control wheel                                                            |
|             | Autopilot disengage override by moving the control                                       |
|             | Normal feel at once after an autopilot override                                          |
|             | Gentle return to center when the autopilot disconnects                                   |
|             | Trim Adjustment moves Control wheel                                                      |
|             | Smooth trim with adjustable Trim Torque                                                  |
|             | No trim with hydraulics off (applied when power returns)                                 |
| Rudder Axis |                                                                                          |
|             | Hydraulics: system A or B (with FLT CONTROL at ON), or Standby (STBY RUD)                |
|             | Self-centering                                                                           |
|             | Load increases as the control moves away                                                 |
|             | Load follows the 737's measured pedal force                                              |
|             | Load increases when hydraulics are not available                                         |
|             | No self-centering with hydraulics off (pedals stay where they are left)                  |
|             | Trim adjustment moves rudders                                                            |
|             | Smooth trim with adjustable Trim Torque                                                  |
|             | No trim with hydraulics off (applied when power returns)                                 |
|             | Limit max angle: nose wheel angle at full travel (MSFS)                                  |
| Tiller      |                                                                                          |
|             | Hydraulics: system A (system B with NOSE WHEEL STEERING at ALT)                          |
|             | Self-centering                                                                           |
|             | Load increases as the control moves away                                                 |
|             | Load increases when hydraulics are not available                                         |
|             | Turn damping: resistance grows with turning speed                                        |
|             | Limit max angle: nose wheel angle at full travel (MSFS)                                  |

With MSFS + PMDG 737, the wheel and pedals do not move with aileron or rudder trim (see Software Required).

How each axis follows its hydraulic systems is explained in [HYDRAULICS.md](HYDRAULICS.md).

<img width="612" height="875" alt="image" src="https://github.com/user-attachments/assets/1eb8e76d-13f1-45a9-b1ec-6e47b252bdfb" />


## Building from Source

Requires Windows and the .NET 10 SDK.

```
dotnet build ACL-SIM-2.slnx --configuration Release
dotnet test ACL-SIM-2.slnx --configuration Release
```

The tests run against simulated drives and need no hardware or ProSim. GitHub Actions builds and tests every push and every pull request to `master`.

### Releasing

"Check for updates" in the app installs the latest GitHub release. To make one:

1. Raise `<Version>` in `ACL-SIM-2.csproj` (the window shows it too), and merge to `master`.
2. On an up-to-date `master`, run `.\make release`. It makes `bin\package\ACL-SIM-<version>.zip`, with the Release build in a folder `ACL-SIM-2`, and warns if something is not ready to publish.
3. On GitHub, create a release (not a pre-release) with the same number as its tag, for example `v2.2.0`, and attach that zip.

The app refuses a zip whose version is not that of its tag.


## Improvements from v1.0:

- **Full RS485 Motor Control**

All motors are now controlled entirely via RS485, eliminating the need for the Arduino-based controller used in v1.0.



- **Simplified Wiring**
 
The system features a streamlined wiring design, reducing complexity and minimizing the risk of connection errors.


- **Enhanced Motion Control**

Advanced motion parameters have been introduced to provide smoother and more precise motor movements.


- **Encoder-Based Accuracy**

Position calculations and calibration now rely on encoder feedback, resulting in significantly improved accuracy compared to the manual scaling factors used in v1.0.


- **Improved Autopilot Disengage Detection**

Autopilot override is now triggered by detecting load changes in the control mechanism, offering a more reliable approach than the position-difference method used previously.


- **Refined Self-Centering and Reverser Detection**
 
Updated algorithms provide more accurate self-centering behavior and improved detection of auto-reverser states.


- **Upgraded User Interface**
 
The UI has been enhanced for easier configuration, better usability, and improved real-time monitoring.
