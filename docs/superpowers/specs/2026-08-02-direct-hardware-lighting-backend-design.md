> **Частково застаріло.** SMBus/ENE-шлях, описаний тут, не спрацював і видалений з коду.
> Реалізований бекенд — USB HID; див.
> [плани/2026-08-02-aura-usb-lighting-backend.md](../plans/2026-08-02-aura-usb-lighting-backend.md).

# Direct Hardware Lighting Backend — Design Specification

Date: 2026-08-02

## Goal

Drive every lighting zone from the controller application itself, with no ASUS software installed. The Aura SDK COM server, the AURA Service and the Aac HAL packages are removed from the runtime requirements and replaced by direct hardware access.

## Why

The Aura SDK is only a relay: it forwards colors to `LightingService.exe`, which loads vendor HALs that talk to the hardware. That chain adds a permanently running service, a device-support database that must know the board, an installer stack whose uninstallers remove shared components, and a competitor for LED ownership. The hardware underneath is reachable directly.

## Confirmed hardware context

- Motherboard: ASUS ROG STRIX Z790-H GAMING WIFI. Its lighting controller is not on the system SMBus: it is a USB device, `AURA LED Controller`, `USB\VID_0B05&PID_19AF`, exposed as a vendor-defined HID interface on `MI_02`. The onboard zone and the three addressable headers hang off it.
- GPU: ASUS NVIDIA GeForce RTX 4070 Ti SUPER, ENE-class controller on the card's own I2C bus.
- The HID interface opens for read and write from an ordinary user process, with no ASUS service running and without administrator rights. Verified on the machine.

### Why not SMBus

The first version of this design routed the board zones over the system SMBus through the PawnIO `SmbusI801` module, assuming `0x4E` and `0x4F` were slave addresses. They are not: on this generation those are the Super-I/O index and data ports, and the board's lighting moved to USB. The SMBus path was built and measured rather than argued about — PawnIO opened, the module loaded, `ioctl_identity` succeeded, and a scan of the entire permitted address range answered on exactly three addresses, `0x44`, `0x49` and `0x4B`, none of which returns anything but zeros for the ENE device-name window. There is no lighting controller on that bus. That work stays in the branch history and is removed by this design.

## Architecture

`ILightingBackend` stays as the seam. `AuraLightingBackend` is replaced by `DirectLightingBackend`, which owns two transports:

| Transport | Zones | Path |
| --- | --- | --- |
| `IAuraUsbTransport` | mainboard zone, addressable headers 1-3 | Windows HID: `CreateFile` on the device interface path, `hid.dll` for enumeration and report metadata |
| `IGpuI2cTransport` | GPU zone | P/Invoke into `nvapi64.dll`, I2C write on the card's bus |

No new package references, no kernel driver, and no elevation for the board path.

The Aura USB protocol is a stream of 65-byte reports whose first byte is `0xEC`: `0xEC 0x82` asks for the firmware version and is answered with `0xEC 0x02`, `0xEC 0xB0` asks for the configuration table and is answered with `0xEC 0x30`, and `0xEC 0x52 0x53 0x00 0x01` switches the controller into direct mode. The direct-write and commit layout is derived from the device's own configuration table during implementation instead of being assumed, because header count and LED capacity differ per board.

## Safety requirements

These are requirements, not optimizations:

- The application writes to no bus shared with memory modules. The USB path cannot reach DIMM SPD at all, which removes the sharpest hazard of the earlier design instead of guarding against it.
- One process at a time may hold the device open for writing. The transport opens it once, keeps the handle for its lifetime, and releases it on shutdown so another tool can take over.
- Frame writes stay at the existing 1 Hz cadence.
- A transport failure is logged and skipped like any other lighting error. The sampling loop keeps running, and an absent controller degrades to no lighting rather than to a crash.

## What does not change

Telemetry sources, gradients, `MetricTracker`, `TelemetryColorPolicy`, `LightingPolicy`, `LightingFrame`, the tray menu, the three operating modes, `config.json` and its channel mapping, and the `Identify ARGB channels` dialog all stay as they are. The three addressable headers become channels of the Aura USB controller instead of `AddressableStrip N` devices; `ChannelMapping` keeps its current shape and meaning.

## Testing

- A fake transport that records reports, covering: request encoding, direct-mode entry, channel mapping to headers, per-mode frame application, and the identification colours.
- Controller discovery against a fake device list, including the no-device-found path.
- Hardware verification stays the existing `Identify ARGB channels` command: header 1 red, header 2 green, header 3 blue.

## Delivery stages

Each stage is independently shippable.

1. **USB stage.** `IAuraUsbTransport` over Windows HID, the Aura report protocol, device discovery, mainboard and three headers, and removal of the SMBus and ENE code the measurement disproved. At the end of this stage the application controls interior and front lighting with no ASUS software present and without elevation.
2. **GPU stage.** `IGpuI2cTransport` over NVAPI, GPU zone restored, full parity with the original specification.
3. **Removal stage.** Delete `AuraLightingBackend`, `AuraSdkFacade`, the STA worker and their tests; drop the ASUS lighting services from `ConflictDetector`; update README prerequisites.

## Risks

- The Aura USB report layout beyond the four known commands is undocumented and is read from the device. If the configuration table does not describe the headers usefully, the fallback is a byte-level comparison against what the vendor software sends, which costs time but is bounded.
- The GPU controller address and NVAPI's I2C entry points are undocumented and taken from open implementations. The board stage is predictable; the GPU stage stays exploratory.
- Losing the vendor service also loses its LED state restore on resume; the controller re-applies its own frame every second, which covers the same ground.
- PawnIO remains required for CPU temperatures. It is no longer required for lighting.

## Out of scope

Fan or pump control, per-LED effects and animations, RAM and peripheral lighting, and any user interface beyond the existing tray menu.
