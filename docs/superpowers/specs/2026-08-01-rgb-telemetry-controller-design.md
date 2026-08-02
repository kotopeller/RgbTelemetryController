> **Історичний документ.** Описує першу версію на ASUS Aura SDK, який видалений з коду.
> Актуальний опис — у [README](../../../README.md) та
> [docs/hardware-playbook.md](../../hardware-playbook.md).

# RGB Telemetry Controller — Design Specification

Date: 2026-08-01

## Goal

Create a local Windows tray application that controls the computer's ASUS-compatible lighting through the already installed Aura SDK. Lighting must visualize live system telemetry and provide three persistent operating modes without requiring iCUE, legacy AURA, Armoury Crate, or SignalRGB to run.

## Confirmed hardware and software context

- Motherboard: ASUS ROG STRIX Z790-H GAMING WIFI.
- CPU: Intel Core i7-14700KF.
- GPU: ASUS NVIDIA GeForce RTX 4070 Ti SUPER.
- Installed Aura SDK COM server: `aura.sdk.1`, Aura SDK 3.04.04.
- Aura SDK enumeration exposes:
  - `Vga 1`: 4 LEDs;
  - `Mainboard_Master`: 4 LEDs;
  - `AddressableStrip 1`: 120 LEDs;
  - `AddressableStrip 2`: 120 LEDs;
  - `AddressableStrip 3`: 120 LEDs.
- iCUE 5.48.58 detects the ASUS motherboard and GPU, but its Temperature lighting effect accepts temperature sensors only and cannot use CPU/GPU load as the color source.
- Legacy AURA 1.07.84 supports CPU load, CPU temperature, and GPU temperature, but not GPU load.
- HWiNFO64 8.30 is installed, but the controller will not rely on its time-limited shared-memory interface.

## Selected approach

Build a small .NET tray application using:

- ASUS Aura SDK COM API for LED enumeration and color application;
- LibreHardwareMonitor for CPU package temperature and total CPU load;
- LibreHardwareMonitor's NVIDIA readings, with NVIDIA NVML as a fallback for GPU core temperature and GPU core utilization;
- a per-user JSON configuration file for channel mapping, thresholds, and the last active mode;
- a Windows Scheduled Task, configured for the interactive user and highest available privileges, for automatic startup and access to low-level hardware sensors.

The application is a single-instance desktop process. It does not install a separate Windows service.

## Lighting zones

The physical purpose of each `AddressableStrip` channel is not assumed. A one-time identification command assigns solid colors:

- Strip 1: red;
- Strip 2: green;
- Strip 3: blue.

The command opens a compact identification dialog while the diagnostic colors are active. The dialog has three uniquely constrained selectors for `Front`, `Water block`, and `Internal zone`; each selector chooses Strip 1, 2, or 3, and the same strip cannot be assigned twice. Saving the dialog validates and persists the resulting mapping:

- front case lighting;
- CPU water-block lighting;
- the remaining internal lighting zone.

The GPU is mapped directly to `Vga 1`. `Mainboard_Master` remains controllable and follows the internal system-temperature zone unless the user later disables it in the JSON configuration.

## Telemetry and color policy

### System temperature

System temperature is the maximum of:

- CPU Package temperature;
- GPU Core temperature.

The controller uses a continuous piecewise-linear RGB gradient:

| Temperature | Color |
| --- | --- |
| 35°C or lower | Blue |
| 50°C | Green |
| 70°C | Yellow |
| 85°C or higher | Red |

Values between control points are interpolated continuously. Values outside the range are clamped to the nearest endpoint color.

### CPU and GPU load

CPU load is total processor utilization. GPU load is NVIDIA GPU core utilization.

Both use the following continuous gradient:

| Load | Color |
| --- | --- |
| 10% or lower | Green |
| 50% | Yellow |
| 90% or higher | Red |

Values between control points are interpolated continuously and clamped outside the range.

### Sampling and smoothing

- Sensors are sampled once per second.
- Normal changes use an exponential moving average with an effective settling period of approximately three seconds.
- A raw reading that reaches the red endpoint bypasses smoothing, so a critical state is displayed immediately.
- Invalid, NaN, and clearly impossible readings are rejected before smoothing.

## Operating modes

The tray application exposes exactly three mutually exclusive modes.

### Dynamic

- Front lighting: system-temperature gradient.
- Water block: CPU-load gradient.
- GPU lighting: GPU-load gradient.
- Remaining internal ARGB zone: system-temperature gradient.
- `Mainboard_Master`: system-temperature gradient, unless disabled in configuration.

### Interior only

- Front lighting: off.
- Water block: CPU-load gradient.
- GPU lighting: GPU-load gradient.
- Remaining internal ARGB zone: system-temperature gradient.
- `Mainboard_Master`: system-temperature gradient, unless disabled in configuration.

### All off

- Every Aura-controlled LED is set to black, including the GPU, motherboard, and all three addressable strips.

The selected mode is saved immediately and restored on the next launch, including `All off`.

## Tray interface

The notification-area menu contains:

- `Dynamic`;
- `Interior only`;
- `All off`;
- `Identify ARGB channels`;
- `Open log`;
- `Exit`.

The checked menu item always reflects the active mode. The tooltip shows the active mode and latest valid CPU temperature, GPU temperature, CPU load, and GPU load. `Identify ARGB channels` opens only the compact mapping dialog described above; no full settings window is required for the initial version.

## Configuration and storage

Runtime data is stored under `%LOCALAPPDATA%\RgbTelemetryController`:

- `config.json`: channel mapping, color control points, smoothing settings, enabled zones, and last mode;
- `logs\controller.log`: bounded diagnostic log files.

Configuration writes are atomic: write a temporary file in the same directory and replace the previous configuration only after successful serialization. If configuration is missing, the application creates safe defaults and requires channel identification before enabling dynamic output.

## Startup and privileges

Installation creates a Scheduled Task that:

- runs when the current user logs on;
- runs only in that user's interactive session so the tray icon is visible;
- runs with the highest available privileges;
- starts only one application instance.

The task stores an explicit absolute executable path. Uninstallation removes only this task and the controller files created by the project; it does not remove ASUS, NVIDIA, Corsair, or HWiNFO software.

## Conflict handling

iCUE and legacy AURA can compete with the Aura SDK for the same lighting devices.

- On startup and periodically thereafter, the controller checks for conflicting RGB processes.
- If a conflict is detected, it stops applying colors, retains the requested mode, and displays one tray notification naming the conflict.
- It never terminates another application automatically.
- When the conflict disappears, it reacquires Aura SDK control and resumes the selected mode automatically.

## Sensor and hardware failure behavior

- A missing sensor retains its last valid value for up to 10 seconds.
- After 10 seconds, only the zones dependent on that sensor become dim purple.
- A tray notification identifies the missing sensor.
- Normal output resumes automatically after two consecutive valid readings.
- If Aura SDK enumeration changes or a configured channel is absent, the application does not guess a new mapping. The affected zone becomes unavailable and channel identification must be run again.
- Unhandled errors are logged; the sampling loop continues when safe instead of terminating the tray application.

## Exit behavior

On normal exit, the controller stops sampling, releases Aura SDK control, and removes its tray icon. It does not alter the persisted mode. Lighting after release is controlled by the hardware or any other RGB software that subsequently acquires the devices.

## Logging and privacy

- Logs contain application events, device names, sensor labels, numeric readings involved in an error, and exception details.
- Logs do not contain usernames, file inventories, network addresses, serial numbers, or unrelated system information.
- Logs rotate by size and retain a small bounded history.

## Verification strategy

Automated tests cover:

- piecewise color interpolation and endpoint clamping;
- immediate escalation to red and normal smoothing behavior;
- mode-to-zone output masks;
- configuration defaults, atomic persistence, and migration handling;
- sensor timeout and recovery logic;
- single-instance enforcement;
- conflict-state transitions.

Hardware verification covers:

1. Aura SDK enumerates the expected GPU, motherboard, and three addressable strips.
2. Red/green/blue channel identification produces an unambiguous physical mapping.
3. CPU load changes the water-block color without changing GPU load lighting.
4. GPU load changes the GPU color without changing the water-block lighting.
5. The front and remaining internal zone follow the maximum of CPU Package and GPU Core temperatures.
6. `Interior only` turns off the front and leaves internal telemetry lighting active.
7. `All off` turns off every Aura-controlled LED.
8. The last mode survives application restart and Windows sign-out/sign-in.
9. A running iCUE or AURA instance suspends output and produces a clear notification without being terminated.
10. Sensor loss and recovery follow the 10-second hold and dim-purple fallback behavior.

## Acceptance criteria

The work is complete when:

- all three modes are selectable from the tray and behave as specified;
- all telemetry mappings update independently and smoothly;
- channel mapping persists after reboot;
- autostart restores the last mode without a recurring UAC prompt;
- iCUE/AURA conflicts are handled without process termination or corrupted lighting state;
- automated tests pass and the ten hardware checks above are recorded as passed or explicitly reported as blocked by unavailable physical confirmation.

## Non-goals

- Replacing fan or pump control.
- Changing BIOS lighting settings.
- Supporting non-ASUS RGB controllers in the initial version.
- Providing animations, music synchronization, game integrations, or a full graphical settings window.
- Modifying or uninstalling iCUE, AURA, Armoury Crate components, HWiNFO, or NVIDIA drivers.
