# MsfsProbe (spike)

Can ACL-SIM-2 run on **MSFS + PMDG 737** instead of ProSim, with MSFS on another PC? This console tool connects to
MSFS over SimConnect (local or remote), watches the standard MSFS variables and the PMDG 737 data, and logs every
change. Its log shows which values exist, their ranges and how often they update, so we can decide how each ProSim
value the app uses (`IAircraftManager`) is replaced.

It changes nothing in the sim, except the events you send with `E` (below).

## Build (ACL-SIM-2 PC)

Uses the SimConnect DLLs in `lib/msfs`, like the app. Not in `ACL-SIM-2.slnx` (a diagnostic tool, not part of the
app).

```
dotnet build Tools/MsfsProbe/MsfsProbe.csproj
Tools\MsfsProbe\bin\Debug\net10.0-windows\MsfsProbe.exe --help
```

## Setup on the MSFS PC

1. **Let SimConnect accept network clients.** Close MSFS and edit `SimConnect.xml`. It is usually in one of these:
   - MSFS 2020 Store: `%LOCALAPPDATA%\Packages\Microsoft.FlightSimulator_8wekyb3d8bbwe\LocalCache\`
   - MSFS 2020 Steam: `%APPDATA%\Microsoft Flight Simulator\`
   - MSFS 2024 Store: `%LOCALAPPDATA%\Packages\Microsoft.Limitless_8wekyb3d8bbwe\LocalCache\`
   - MSFS 2024 Steam: `%APPDATA%\Microsoft Flight Simulator 2024\`

   Add this block inside `<SimBase.Document>`, next to the existing `<SimConnect.Comm>` entries:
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
2. **Firewall:** allow inbound TCP port 500 (or the port you chose) on the MSFS PC.
3. **PMDG data broadcast:** in `737NG3_Options.ini` (the PMDG 737's `work` folder; search the MSFS folders above for
   that file name), add these lines, then restart MSFS:
   ```ini
   [SDK]
   EnableDataBroadcast=1
   ```
4. **PMDG header:** copy `PMDG_NG3_SDK.h` from the PMDG 737 package's `Documentation\SDK` folder to the ACL-SIM-2 PC.
   With it the log names every PMDG value; without it the PMDG data is logged as raw bytes.

## Run

```
MsfsProbe.exe --host 192.168.1.50 --pmdg-header PMDG_NG3_SDK.h --send-event EVT_MCP_DISENGAGE_BAR
```

- `--print-layout` (with `--pmdg-header`) lists every PMDG value with its offset and the `EVT_` event ids, then exits.
  Use it to find the exact name of an event to send.
- Keys: **M** adds a note to the log (type what you are about to do, Enter; the probe keeps recording while you
  type), **S** prints the summary, **E** sends the `--send-event` events, **Q** quits and writes the summary.
- The probe can be started before MSFS; it retries every 5 s. A remote connect attempt can block ~20 s; press
  Ctrl+C twice to exit at once.
- Log: `%APPDATA%\ACL-SIM-2\msfs-probe\probe-<date>-<time>.log`.

## Test sequence

Load the PMDG 737, start the probe, and press **M** before each step to name it in the log:

1. **Controls:** yoke full forward / back, wheel full left / right, pedals full left / right, tiller full left /
   right (slowly, then quickly).
2. **Trim:** aileron trim and rudder trim full each way and back to 0. Stabilizer trim a few seconds each way.
   See **Trim test** below: the PMDG publishes no aileron / rudder trim value, so that one needs hands off.
3. **Hydraulics** (on the ground, engines running, or with electric pumps):
   - all pumps on, then system A pumps off, then B, then both, then back on;
   - FLT CONTROL A to STBY RUD and to OFF, then B, back to ON;
   - NOSE WHEEL STEERING to ALT and back.
4. **Autopilot in flight:** engage CMD A, make turns and climbs and descents (the yoke should follow), CWS if
   possible. Disconnect once with the yoke AP disconnect button and once with the MCP disengage bar.
5. **Override test:** engage CMD A again and press **E** to send the disengage event. Note whether the AP disconnects.
6. **Stall:** slow down until the stick shaker runs.
7. **Pause** and unpause the sim.

Then press **Q** and send the log file back.

## Trim test (aileron and rudder)

The PMDG 737 publishes no aileron or rudder trim position: `PMDG_NG3_Data` has no such value, and MSFS's
`AILERON TRIM PCT` / `RUDDER TRIM PCT` / `AILERON TRIM` / `RUDDER TRIM` stayed 0 while trimming (logs 2026-12-13).
This test looks for the trim another way:

- **Events:** the probe logs every trim event it can see (`EVENT ...` lines): MSFS's trim events, PMDG's own
  `EVT_..TRIM..` events, and `ROTOR_BRAKE`, which PMDG uses for cockpit clicks in MSFS (named after the PMDG event
  it carries).
- **What the trim moves:** aileron trim turns the wheel, rudder trim moves the pedals and the rudder. With nobody
  touching the controls, `YOKE X INDICATOR` / `AILERON POSITION` and `RUDDER PEDAL INDICATOR` / `RUDDER POSITION` /
  `RUDDER DEFLECTION PCT` should then move with the trim alone, while `YOKE X POSITION` / `RUDDER PEDAL POSITION`
  (the hardware) stay still.

On the ground, parking brake set, **hydraulics on** (engines running or both electric pumps), autopilot off:

1. **Hands and feet off** the yoke, pedals and tiller for the whole test (and ACL-SIM closed, so its motors do not
   move them either).
2. **M** `aileron trim left`, then hold the aileron trim switch left (virtual cockpit) for 5 s. Wait 3 s.
3. **M** `aileron trim right`, hold right for 10 s. Wait 3 s.
4. **M** `aileron trim to zero`, trim back to 0 on the indicator.
5. **M** `rudder trim left`, turn the rudder trim knob left for 5 s. Wait 3 s.
6. **M** `rudder trim right`, right for 10 s. Wait 3 s.
7. **M** `rudder trim to zero`, back to 0.
8. If you have hardware trim switches mapped in MSFS, **M** `hardware trim`, then repeat 2-7 briefly with them.
9. **Q**, and send the log.

## What the log answers

| Question | Where |
|---|---|
| Do the surface positions follow the autopilot, and how often do they update? | Summary: `ELEVATOR` / `AILERON` lines, `interval` column |
| Range of yoke / pedal / tiller positions (Center Controls maps them to 0..1024) | `YOKE`, `RUDDER PEDAL`, `STEER INPUT CONTROL` min / max |
| Do the MSFS trim variables follow the PMDG trim? Range? | `AILERON TRIM PCT`, `RUDDER TRIM PCT` (no: always 0) |
| What do the trim switches send, and does the trim show in the controls? | `EVENT` lines; the INDICATOR / surface values against the POSITION ones during the trim test |
| Hydraulic pressures as numbers, or only LOW PRESSURE lights? | `HYDRAULIC PRESSURE:1/2` and the PMDG `HYD_` values |
| FLT CONTROL, STBY RUD, NWS switch, stick shaker, CMD / CWS lights | PMDG values that changed |
| Does an event from the ACL PC disconnect the PMDG autopilot? | the lines after `Sent ...` |
| Is the remote link fast enough? | `interval` of the variables while moving |
