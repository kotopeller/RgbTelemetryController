# Direct Hardware Lighting Backend — Design Specification

Date: 2026-08-02

## Goal

Drive every lighting zone from the controller application itself, with no ASUS software installed. The Aura SDK COM server, the AURA Service and the Aac HAL packages are removed from the runtime requirements and replaced by direct hardware access.

## Why

The Aura SDK is only a relay: it forwards colors to `LightingService.exe`, which loads vendor HALs that talk to the hardware. That chain adds a permanently running service, a device-support database that must know the board, an installer stack whose uninstallers remove shared components, and a competitor for LED ownership. The hardware underneath is reachable directly.

## Confirmed hardware context

- Motherboard: ASUS ROG STRIX Z790-H GAMING WIFI, ENE 6K75 lighting controller (identified in `AacMbHal` diagnostics), one onboard zone plus three addressable headers.
- GPU: ASUS NVIDIA GeForce RTX 4070 Ti SUPER, ENE-class controller on the card's own I2C bus.
- PawnIO is installed and running as a PnP root device; LibreHardwareMonitorLib 0.9.6 is already referenced and ships a `SmbusI801` PawnIO module.

## Architecture

`ILightingBackend` stays as the seam. `AuraLightingBackend` is replaced by `DirectLightingBackend`, which owns two transports:

| Transport | Zones | Path |
| --- | --- | --- |
| `ISmbusTransport` | mainboard zone, addressable headers 1-3 | `LibreHardwareMonitor.PawnIo.PawnIo` with the `SmbusI801` module, over the installed PawnIO driver |
| `IGpuI2cTransport` | GPU zone | P/Invoke into `nvapi64.dll`, I2C write on the card's bus |

No new package references and no new kernel driver: both paths reuse what the application already depends on.

The ENE register protocol is the same on both buses — select a register address, write the payload, commit — so the encoding lives in one `EneController` type that a transport is injected into. Discovery probes candidate addresses and reads the controller signature rather than hard-coding an address.

## Safety requirements

These are requirements, not optimizations:

- The SMBus transport rejects addresses `0x50`-`0x57` unconditionally. Those are DIMM SPD; a stray write corrupts memory configuration. The guard lives in the transport, below every caller, and is covered by a test.
- SMBus access is serialized through the system SMBus mutex, so a concurrent monitoring tool cannot interleave a transaction.
- Frame writes stay at the existing 1 Hz cadence; no busy polling of the bus.
- A transport failure is logged and skipped like any other lighting error. The sampling loop keeps running.

## What does not change

Telemetry sources, gradients, `MetricTracker`, `TelemetryColorPolicy`, `LightingPolicy`, `LightingFrame`, the tray menu, the three operating modes, `config.json` and its channel mapping, and the `Identify ARGB channels` dialog all stay as they are. The three addressable headers become channels of the ENE controller instead of `AddressableStrip N` devices; `ChannelMapping` keeps its current shape and meaning.

## Testing

- Fake transports covering: ENE register encoding, the SPD address guard, channel mapping to headers, and frame application per operating mode.
- Controller discovery against a fake bus that answers the signature probe, including the no-controller-found path.
- Hardware verification stays the existing `Identify ARGB channels` command: strip 1 red, strip 2 green, strip 3 blue.

## Delivery stages

Each stage is independently shippable.

1. **SMBus stage.** `ISmbusTransport`, `EneController`, discovery, mainboard and three headers. At the end of this stage the application controls interior and front lighting with no ASUS software present.
2. **GPU stage.** `IGpuI2cTransport` over NVAPI, GPU zone restored, full parity with the original specification.
3. **Removal stage.** Delete `AuraLightingBackend`, `AuraSdkFacade`, the STA worker and their tests; drop the ASUS lighting services from `ConflictDetector`; update README prerequisites.

## Risks

- The ENE register map and the GPU controller address are undocumented and taken from open implementations. The board stage is predictable; the GPU stage is exploratory and may need iteration against the card's firmware.
- PawnIO must be installed for the SMBus path, exactly as it already must be for CPU temperatures. Its absence is a startup-time diagnostic, not a crash.
- Losing the vendor service also loses its LED state restore on resume; the controller re-applies its own frame every second, which covers the same ground.

## Out of scope

Fan or pump control, per-LED effects and animations, RAM and peripheral lighting, and any user interface beyond the existing tray menu.
