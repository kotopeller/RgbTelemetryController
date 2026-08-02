# Aura USB Lighting Backend Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Supersedes:** `2026-08-02-direct-hardware-lighting-backend.md`. Tasks 1-8 of that plan built an SMBus path that measurement disproved: the board's lighting controller is a USB device, not an SMBus slave. Its commits stay in the branch history; Task 3 of this plan deletes the code.

**Goal:** Drive the mainboard zone, the three addressable headers and the GPU zone directly, with no ASUS software, no kernel driver for lighting, and no elevation for the board path.

**Architecture:** `ILightingBackend` stays the seam. `DirectLightingBackend` talks to the `AURA LED Controller` (`USB\VID_0B05&PID_19AF`) through a Windows HID transport using 65-byte reports, and to the GPU through NVAPI I2C. Protocol encoding is separate from transport, so every packet is testable without hardware.

**Tech Stack:** .NET 10 (`net10.0-windows`), C#, WinForms tray host, xUnit, Windows HID (`hid.dll`, `setupapi.dll`), NVAPI.

## Global Constraints

- Target framework `net10.0-windows`, `PlatformTarget` x64, nullable enabled, `TreatWarningsAsErrors` — a warning fails the build.
- No new package references. HID and NVAPI are reached by P/Invoke.
- The board path must work without administrator rights. Nothing in it may require elevation.
- Reports are 65 bytes: byte 0 is the report id `0xEC`, bytes 1-64 are payload.
- Known protocol constants, verified from the OpenRGB project's documentation: `0xEC 0x82` requests the firmware version and is answered by `0xEC 0x02`; `0xEC 0xB0` requests the configuration table and is answered by `0xEC 0x30`; `0xEC 0x52 0x53 0x00 0x01` switches the controller to direct mode.
- Frame cadence stays 1 Hz.
- Tests are xUnit; every task ends green with `dotnet test RgbTelemetryController.sln`.
- Style: file-scoped namespaces, `sealed` types, `ArgumentNullException.ThrowIfNull`, records for value shapes.

---

## File Structure

**Created:**

| File | Responsibility |
| --- | --- |
| `src/RgbTelemetryController.App/Lighting/Usb/IAuraUsbTransport.cs` | Report-level device access: write a report, read a report |
| `src/RgbTelemetryController.App/Lighting/Usb/HidAuraUsbTransport.cs` | `IAuraUsbTransport` over Windows HID |
| `src/RgbTelemetryController.App/Lighting/Usb/HidDeviceEnumerator.cs` | Finds the Aura interface path by vendor and product id |
| `src/RgbTelemetryController.App/Lighting/Aura/AuraReports.cs` | Report constants and encoders |
| `src/RgbTelemetryController.App/Lighting/Aura/AuraController.cs` | Firmware query, config table, direct mode, zone writes, commit |
| `tests/RgbTelemetryController.App.Tests/Lighting/FakeAuraUsbTransport.cs` | Recording fake |
| `tests/RgbTelemetryController.App.Tests/Lighting/AuraReportsTests.cs` | Encoding |
| `tests/RgbTelemetryController.App.Tests/Lighting/AuraControllerTests.cs` | Sequences |

**Modified:** `DirectLightingBackend.cs` and its tests (Task 3), `AppHost.cs` (Task 4).

**Deleted in Task 3:** `Lighting/Smbus/` (three files), `Lighting/Ene/` (three files), and the tests `SmbusAddressGuardTests.cs`, `FakeSmbusTransport.cs`, `EneControllerTests.cs`, `EneDiscoveryTests.cs`.

---

## Task 1: HID transport

**Files:**
- Create: `src/RgbTelemetryController.App/Lighting/Usb/IAuraUsbTransport.cs`
- Create: `src/RgbTelemetryController.App/Lighting/Usb/HidDeviceEnumerator.cs`
- Create: `src/RgbTelemetryController.App/Lighting/Usb/HidAuraUsbTransport.cs`
- Create: `tests/RgbTelemetryController.App.Tests/Lighting/FakeAuraUsbTransport.cs`

**Interfaces:**
- Consumes: nothing.
- Produces:
  - `interface IAuraUsbTransport : IDisposable` with `void WriteReport(ReadOnlySpan<byte> report)` and `int ReadReport(Span<byte> report)`.
  - `static class HidDeviceEnumerator` with `static IReadOnlyList<string> FindDevicePaths(ushort vendorId, ushort productId)`.
  - `sealed class HidAuraUsbTransport : IAuraUsbTransport` with `static HidAuraUsbTransport Open()` and `const ushort VendorId = 0x0B05`, `const ushort ProductId = 0x19AF`, `const int ReportLength = 65`.
  - `internal sealed class FakeAuraUsbTransport : IAuraUsbTransport` with `List<byte[]> Written`, `Queue<byte[]> Responses`, `bool Disposed`.

The enumerator uses `SetupDiGetClassDevs` with the HID class GUID `{4D1E55B2-F16F-11CF-88CB-001111000030}`, walks the interfaces, opens each with `CreateFile`, and keeps those whose `HidD_GetAttributes` match. The transport opens the first match with read and write access, `FILE_SHARE_READ | FILE_SHARE_WRITE`, and writes with `HidD_SetOutputReport` so the call does not block when the device has no interrupt out endpoint.

- [ ] **Step 1: Write the interface and the fake**

```csharp
namespace RgbTelemetryController.App.Lighting.Usb;

public interface IAuraUsbTransport : IDisposable
{
    void WriteReport(ReadOnlySpan<byte> report);

    int ReadReport(Span<byte> report);
}
```

```csharp
using RgbTelemetryController.App.Lighting.Usb;

namespace RgbTelemetryController.App.Tests.Lighting;

internal sealed class FakeAuraUsbTransport : IAuraUsbTransport
{
    public List<byte[]> Written { get; } = [];

    public Queue<byte[]> Responses { get; } = [];

    public bool Disposed { get; private set; }

    public void WriteReport(ReadOnlySpan<byte> report) => Written.Add(report.ToArray());

    public int ReadReport(Span<byte> report)
    {
        if (Responses.Count == 0)
        {
            return 0;
        }

        var response = Responses.Dequeue();
        response.CopyTo(report);
        return response.Length;
    }

    public void Dispose() => Disposed = true;
}
```

- [ ] **Step 2: Write the enumerator and the transport**

Both are P/Invoke edges with no unit tests, exactly like the transport they replace. Required imports: `SetupDiGetClassDevs`, `SetupDiEnumDeviceInterfaces`, `SetupDiGetDeviceInterfaceDetail`, `SetupDiDestroyDeviceInfoList` from `setupapi.dll`; `HidD_GetAttributes`, `HidD_SetOutputReport`, `HidD_GetInputReport` from `hid.dll`; `CreateFileW` and `CloseHandle` from `kernel32.dll`.

`Open()` throws `InvalidOperationException` when no matching device is present, with a message naming the `AURA LED Controller` and the vendor and product ids, so the log entry is diagnosable.

Every handle opened during enumeration must be closed before returning; the only handle that survives is the one the transport keeps.

- [ ] **Step 3: Verify the device is reachable before going further**

Run this against the real machine, without elevation:

```bash
pwsh -NoProfile -Command "Get-PnpDevice -PresentOnly | Where-Object InstanceId -match 'VID_0B05&PID_19AF' | Format-Table -AutoSize Status,Class,FriendlyName"
```

Expected: an `AURA LED Controller` and a HID-compliant vendor-defined device, both `OK`. If they are absent, stop and report — the rest of the plan cannot work.

- [ ] **Step 4: Build**

Run: `dotnet build RgbTelemetryController.sln -c Debug`
Expected: `0 Error(s)`.

- [ ] **Step 5: Commit**

```bash
git add src/RgbTelemetryController.App/Lighting/Usb tests/RgbTelemetryController.App.Tests/Lighting/FakeAuraUsbTransport.cs
git commit -m "feat: reach the Aura USB controller over HID"
```

---

## Task 2: Aura report protocol

**Files:**
- Create: `src/RgbTelemetryController.App/Lighting/Aura/AuraReports.cs`
- Create: `src/RgbTelemetryController.App/Lighting/Aura/AuraController.cs`
- Test: `tests/RgbTelemetryController.App.Tests/Lighting/AuraReportsTests.cs`
- Test: `tests/RgbTelemetryController.App.Tests/Lighting/AuraControllerTests.cs`

**Interfaces:**
- Consumes: `IAuraUsbTransport`, `FakeAuraUsbTransport`, `RgbColor`.
- Produces:
  - `static class AuraReports` with `const byte ReportId = 0xEC`, `const int Length = 65`, and `static byte[] FirmwareRequest()`, `static byte[] ConfigTableRequest()`, `static byte[] DirectModeRequest()`, `static byte[] DirectWrite(byte channel, byte start, IReadOnlyList<RgbColor> colors)`, `static byte[] Commit(byte channel)`.
  - `sealed class AuraController(IAuraUsbTransport transport)` with `string ReadFirmware()`, `byte[] ReadConfigTable()`, `void EnableDirectMode()`, `void WriteChannel(byte channel, IReadOnlyList<RgbColor> colors)`.

`DirectWrite` lays out `0xEC 0x40 channel start count` followed by red, green, blue per LED. `Commit` lays out `0xEC 0x3F channel 0xFF`. Both are the layouts OpenRGB uses for this controller family; Step 4 verifies them against the device before Task 3 depends on them.

- [ ] **Step 1: Write the failing tests**

```csharp
using RgbTelemetryController.App.Lighting.Aura;
using RgbTelemetryController.Core.Color;

namespace RgbTelemetryController.App.Tests.Lighting;

public sealed class AuraReportsTests
{
    [Fact]
    public void Every_report_is_65_bytes_and_starts_with_the_report_id()
    {
        foreach (var report in new[]
                 {
                     AuraReports.FirmwareRequest(),
                     AuraReports.ConfigTableRequest(),
                     AuraReports.DirectModeRequest(),
                     AuraReports.DirectWrite(0, 0, [RgbColor.Red]),
                     AuraReports.Commit(0)
                 })
        {
            Assert.Equal(65, report.Length);
            Assert.Equal(0xEC, report[0]);
        }
    }

    [Fact]
    public void Firmware_and_config_requests_use_their_documented_commands()
    {
        Assert.Equal(0x82, AuraReports.FirmwareRequest()[1]);
        Assert.Equal(0xB0, AuraReports.ConfigTableRequest()[1]);
    }

    [Fact]
    public void Direct_mode_request_carries_its_documented_payload()
    {
        Assert.Equal<byte[]>([0xEC, 0x52, 0x53, 0x00, 0x01], AuraReports.DirectModeRequest()[..5]);
    }

    [Fact]
    public void Direct_write_carries_channel_start_count_then_rgb_triples()
    {
        var report = AuraReports.DirectWrite(2, 0, [new RgbColor(1, 2, 3), new RgbColor(4, 5, 6)]);

        Assert.Equal<byte[]>([0xEC, 0x40, 2, 0, 2, 1, 2, 3, 4, 5, 6], report[..11]);
        Assert.All(report[11..], value => Assert.Equal(0, value));
    }

    [Fact]
    public void Commit_names_its_channel()
    {
        Assert.Equal<byte[]>([0xEC, 0x3F, 3, 0xFF], AuraReports.Commit(3)[..4]);
    }
}
```

```csharp
using RgbTelemetryController.App.Lighting.Aura;
using RgbTelemetryController.Core.Color;

namespace RgbTelemetryController.App.Tests.Lighting;

public sealed class AuraControllerTests
{
    [Fact]
    public void Firmware_read_sends_the_request_and_decodes_the_answer()
    {
        var transport = new FakeAuraUsbTransport();
        var response = new byte[65];
        response[0] = 0xEC;
        response[1] = 0x02;
        "AUMA0-E6K5"u8.CopyTo(response.AsSpan(2));
        transport.Responses.Enqueue(response);

        var firmware = new AuraController(transport).ReadFirmware();

        Assert.Equal(0x82, Assert.Single(transport.Written)[1]);
        Assert.StartsWith("AUMA0", firmware, StringComparison.Ordinal);
    }

    [Fact]
    public void Channel_write_sends_the_data_then_the_commit_for_that_channel()
    {
        var transport = new FakeAuraUsbTransport();

        new AuraController(transport).WriteChannel(1, [RgbColor.Green]);

        Assert.Equal(2, transport.Written.Count);
        Assert.Equal(0x40, transport.Written[0][1]);
        Assert.Equal(1, transport.Written[0][2]);
        Assert.Equal(0x3F, transport.Written[1][1]);
        Assert.Equal(1, transport.Written[1][2]);
    }

    [Fact]
    public void Direct_mode_is_requested_once_per_call()
    {
        var transport = new FakeAuraUsbTransport();

        new AuraController(transport).EnableDirectMode();

        Assert.Equal<byte[]>([0xEC, 0x52, 0x53, 0x00, 0x01], Assert.Single(transport.Written)[..5]);
    }
}
```

- [ ] **Step 2: Run the tests to verify they fail**

Run: `dotnet test tests\RgbTelemetryController.App.Tests\RgbTelemetryController.App.Tests.csproj --filter FullyQualifiedName~Aura`
Expected: build error, `AuraReports` does not exist.

- [ ] **Step 3: Implement both types**

```csharp
using RgbTelemetryController.Core.Color;

namespace RgbTelemetryController.App.Lighting.Aura;

public static class AuraReports
{
    public const byte ReportId = 0xEC;
    public const int Length = 65;

    private const byte FirmwareCommand = 0x82;
    private const byte ConfigTableCommand = 0xB0;
    private const byte DirectWriteCommand = 0x40;
    private const byte CommitCommand = 0x3F;

    public static byte[] FirmwareRequest() => Create(FirmwareCommand);

    public static byte[] ConfigTableRequest() => Create(ConfigTableCommand);

    public static byte[] DirectModeRequest()
    {
        var report = Create(0x52);
        report[2] = 0x53;
        report[3] = 0x00;
        report[4] = 0x01;
        return report;
    }

    public static byte[] DirectWrite(byte channel, byte start, IReadOnlyList<RgbColor> colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        var report = Create(DirectWriteCommand);
        report[2] = channel;
        report[3] = start;
        report[4] = (byte)colors.Count;
        for (var index = 0; index < colors.Count; index++)
        {
            var offset = 5 + (index * 3);
            report[offset] = colors[index].R;
            report[offset + 1] = colors[index].G;
            report[offset + 2] = colors[index].B;
        }

        return report;
    }

    public static byte[] Commit(byte channel)
    {
        var report = Create(CommitCommand);
        report[2] = channel;
        report[3] = 0xFF;
        return report;
    }

    private static byte[] Create(byte command)
    {
        var report = new byte[Length];
        report[0] = ReportId;
        report[1] = command;
        return report;
    }
}
```

```csharp
using System.Text;
using RgbTelemetryController.App.Lighting.Usb;
using RgbTelemetryController.Core.Color;

namespace RgbTelemetryController.App.Lighting.Aura;

public sealed class AuraController
{
    private readonly IAuraUsbTransport _transport;

    public AuraController(IAuraUsbTransport transport)
    {
        ArgumentNullException.ThrowIfNull(transport);
        _transport = transport;
    }

    public string ReadFirmware() => Encoding.ASCII
        .GetString(Request(AuraReports.FirmwareRequest()).AsSpan(2, 16))
        .TrimEnd('\0');

    public byte[] ReadConfigTable() => Request(AuraReports.ConfigTableRequest());

    public void EnableDirectMode() => _transport.WriteReport(AuraReports.DirectModeRequest());

    public void WriteChannel(byte channel, IReadOnlyList<RgbColor> colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        _transport.WriteReport(AuraReports.DirectWrite(channel, 0, colors));
        _transport.WriteReport(AuraReports.Commit(channel));
    }

    private byte[] Request(byte[] report)
    {
        _transport.WriteReport(report);
        var response = new byte[AuraReports.Length];
        _ = _transport.ReadReport(response);
        return response;
    }
}
```

- [ ] **Step 4: Run the tests, then confirm the protocol against the real device**

Run: `dotnet test RgbTelemetryController.sln`
Expected: PASS.

Then, on the machine and without elevation, open the transport, call `ReadFirmware` and `ReadConfigTable`, and print both. Expected: a printable firmware string and a non-zero configuration table. Record the table bytes in the task report — Task 3 reads the header count and LED capacity from it. If the device answers only zeros, stop and report: the request layout is wrong and guessing further wastes time.

- [ ] **Step 5: Commit**

```bash
git add src/RgbTelemetryController.App/Lighting/Aura tests/RgbTelemetryController.App.Tests/Lighting/AuraReportsTests.cs tests/RgbTelemetryController.App.Tests/Lighting/AuraControllerTests.cs
git commit -m "feat: encode the Aura USB report protocol"
```

---

## Task 3: Move the backend onto the Aura controller and delete the SMBus stack

**Files:**
- Modify: `src/RgbTelemetryController.App/Lighting/DirectLightingBackend.cs`
- Modify: `tests/RgbTelemetryController.App.Tests/Lighting/DirectLightingBackendTests.cs`
- Delete: `src/RgbTelemetryController.App/Lighting/Smbus/` and `src/RgbTelemetryController.App/Lighting/Ene/`
- Delete: `tests/RgbTelemetryController.App.Tests/Lighting/SmbusAddressGuardTests.cs`, `FakeSmbusTransport.cs`, `EneControllerTests.cs`, `EneDiscoveryTests.cs`

**Interfaces:**
- Consumes: `AuraController`, `IAuraUsbTransport`, `FakeAuraUsbTransport`.
- Produces: `DirectLightingBackend(Func<IAuraUsbTransport> transportFactory)`. `EnumerateAsync` reports `Mainboard`, `Header 1`, `Header 2`, `Header 3`. `ApplyAsync` writes the mainboard zone and the three mapped headers. `IdentifyAsync` writes red, green, blue to headers 1, 2, 3. Channel numbering: the mainboard is channel 0 and `ArgbChannel.StripN` is channel N, unless the configuration table recorded in Task 2 says otherwise, in which case follow the table and say so in the report.

The two files deleted from `Lighting/` have no remaining consumers once this task compiles; that is the check that the deletion is complete.

- [ ] **Step 1: Rewrite the backend tests against the USB fake**

Keep the existing test names. Replace the bus-level assertions with report-level ones: a zone's colour must appear in a `0x40` report whose channel byte is the mapped channel, and each written channel must be followed by its `0x3F` commit. Assert that identification writes red to channel 1, green to 2 and blue to 3, by channel byte rather than by call order. Assert that a released backend disposes the transport exactly once.

- [ ] **Step 2: Run them to verify they fail**

Run: `dotnet test tests\RgbTelemetryController.App.Tests\RgbTelemetryController.App.Tests.csproj --filter FullyQualifiedName~DirectLightingBackendTests`
Expected: build error, the constructor takes the old transport type.

- [ ] **Step 3: Rewrite the backend and delete the dead stack**

Swap the field and constructor to `Func<IAuraUsbTransport>`, replace discovery with `AuraController` construction plus `EnableDirectMode`, and map zones to channels. Then:

```bash
git rm -r src/RgbTelemetryController.App/Lighting/Smbus src/RgbTelemetryController.App/Lighting/Ene
git rm tests/RgbTelemetryController.App.Tests/Lighting/SmbusAddressGuardTests.cs tests/RgbTelemetryController.App.Tests/Lighting/FakeSmbusTransport.cs tests/RgbTelemetryController.App.Tests/Lighting/EneControllerTests.cs tests/RgbTelemetryController.App.Tests/Lighting/EneDiscoveryTests.cs
```

- [ ] **Step 4: Run the whole suite**

Run: `dotnet test RgbTelemetryController.sln`
Expected: PASS, with no reference to the deleted namespaces anywhere.

- [ ] **Step 5: Commit**

```bash
git add -A
git commit -m "feat: drive the board zones over Aura USB and drop the SMBus path"
```

---

## Task 4: Wire it into the application and bring it up on hardware

**Files:**
- Modify: `src/RgbTelemetryController.App/AppHost.cs`

**Interfaces:**
- Consumes: `DirectLightingBackend`, `HidAuraUsbTransport.Open`.
- Produces: the running application drives lighting over USB.

- [ ] **Step 1: Replace the factory**

```csharp
            lightingBackend = new DirectLightingBackend(HidAuraUsbTransport.Open);
```

- [ ] **Step 2: Run the whole suite**

Run: `dotnet test RgbTelemetryController.sln`
Expected: PASS.

- [ ] **Step 3: Commit**

```bash
git add src/RgbTelemetryController.App/AppHost.cs
git commit -m "feat: run the tray application on the Aura USB backend"
```

- [ ] **Step 4: Publish, install and verify on hardware — controller-held**

```bash
dotnet publish src\RgbTelemetryController.App\RgbTelemetryController.App.csproj -c Release -r win-x64 --self-contained true -o artifacts\publish
```

Install with `scripts\install.ps1 -PublishDirectory .\artifacts\publish` from an elevated PowerShell, then run `Identify ARGB channels` from the tray. Expected: header 1 red, header 2 green, header 3 blue, with no ASUS service running. Assign the mapping the user reports, then check `Dynamic` and `Interior only`.

If nothing lights, the configuration table recorded in Task 2 is the next place to look, followed by a byte-level comparison against what the vendor software sends. Change one variable per cycle.

---

## Task 5: NVAPI I2C transport

Unchanged from the superseded plan's Task 9. Create `src/RgbTelemetryController.App/Lighting/Gpu/IGpuI2cTransport.cs` and `NvapiI2cTransport.cs`, resolve every NVAPI function through the single `nvapi_QueryInterface` export, and verify against the card by reading a signature from candidate addresses `0x29`, `0x2A`, `0x66`, `0x67` with a temporary harness that is deleted afterwards.

## Task 6: GPU zone in the backend

Unchanged from the superseded plan's Task 10. `DirectLightingBackend` gains an optional GPU transport factory; a missing or failing GPU bus reports no GPU device and skips `frame.Gpu` rather than failing the frame.

## Task 7: Remove the Aura SDK backend

Unchanged from the superseded plan's Task 11. Delete `AuraLightingBackend.cs`, `AuraSdkFacade.cs`, `AuraStaWorker.cs` and their tests, remove `AuraDeviceMismatchException` handling from `ControllerLoop`, reduce the conflict list to competing user applications, and update the README prerequisites: PawnIO for CPU temperatures only, NVIDIA driver for the GPU zone, no ASUS software.

---

## Self-Review Notes

- Spec coverage: HID transport and discovery (Task 1), report protocol and its device verification (Task 2), board zones plus removal of the disproved path (Task 3), application wiring and hardware bring-up (Task 4), GPU (Tasks 5-6), Aura SDK removal and documentation (Task 7).
- Names used consistently: `IAuraUsbTransport`, `HidAuraUsbTransport`, `HidDeviceEnumerator`, `AuraReports`, `AuraController`, `DirectLightingBackend`, `FakeAuraUsbTransport`.
- Two steps end in observation rather than an assertion — Task 2 Step 4 and Task 4 Step 4 — and both name the expected result and the next move if it does not appear.
- The direct-write and commit layouts in Task 2 are the least certain part of this plan. They are asserted in tests so a later correction is a one-line change with failing tests to guide it, and Task 2 Step 4 confirms them against the device before Task 3 builds on them.

---

## Status, 2026-08-02: parked at Task 2

Tasks 1 and 2 are done and committed. The wall is the controller's mode, not the code.

Measured on the board, unelevated, with no ASUS service running:

- The HID interface enumerates and opens: exactly one path for `VID_0B05` `PID_19AF`.
- Identity works: firmware `ULA3-AR32-0309`, and a configuration table whose six-byte
  descriptor `01 00 00 78 3C 00` repeats three times — three addressable headers, 120 LEDs
  of capacity each, read from the device rather than assumed.
- Control does not. Every report is accepted and ignored; the headers keep running the
  controller's own rainbow. Both the guessed layout and the documented `0x35`/`0x36` pair
  behave the same way, and `0xEC 0x52 0x53 0x00 0x01` neither re-enumerates the device nor
  changes the firmware string.

Cause: the board's headers are in ARGB Gen2 mode and this protocol drives Gen1. OpenRGB
supports this controller for Gen1 only; its users switch the headers to Gen1 in Armoury
Crate first, and issue 4222 exists precisely because doing that switch programmatically
does not work.

Two ways to resume:

1. Flip the headers to Gen1 once in Armoury Crate, then Tasks 3 and 4 proceed as written.
   The vendor stack is not needed afterwards — nothing in this design depends on it.
2. Implement Gen2 from the packet captures attached to OpenRGB issue 3929, which include
   the mode switch, the Gen2 header scan and a set-colour exchange. That is a reverse
   engineering project of its own, not a continuation of Task 3.

Tasks 5 to 7 (NVAPI, GPU zone, Aura SDK removal) are untouched by this and remain valid.

### Update, 2026-08-02 afternoon: Gen1 was not the blocker

The headers were switched to ARGB Gen1 in Armoury Crate, and the behaviour did not change:
every report is still accepted and ignored. What the extra measurements settled:

- Not a mode problem. All three headers report Gen1, 120 LEDs each, 360 of 500 budget.
- Not contention. With LightingService stopped and every Armoury Crate process killed, the
  writes are still ignored.
- Not the report type. The HID interface reports usage page 0x00A1, usage 0xFF72, input and
  output reports of 65 bytes and no feature reports; both HidD_SetOutputReport and WriteFile
  on the interrupt endpoint return success with 65 bytes transferred.
- The real channel is elsewhere: the composite device's MI_00 interface, named `AURA LED
  Controller` and bound to WinUSB with interface GUID {6987B675-8CBC-4BD3-A557-C627CEA223DC},
  initialises but exposes **zero endpoints** (interface class 0xFF). A vendor interface with
  no data endpoints communicates exclusively through control transfers on endpoint 0.

So the control path is a vendor control transfer whose bRequest, wValue and wIndex are not
documented anywhere we have found. Guessing them by sweeping request codes against a device
that drives LED power is not acceptable.

The one remaining evidence-based route is the packet captures attached to OpenRGB issue 3929,
which record exactly these transfers for this controller: AuraGen2SetDevicesToRed.pcapng and
its siblings. Reading them gives the request layout directly. That is a bounded reverse
engineering task, but it is a separate piece of work from this plan's remaining tasks.

## Protocol confirmed on this board — 2026-08-02, evening

Status: **solved**. The parked entry above is superseded. The control path is not the WinUSB
interface at all: it is HID SET_REPORT on interface 2 (`MI_02`), report id `0xEC`, 65 bytes.
The sequence below was captured from Armoury Crate on this very machine (USBPcap, ~51k
packets, 22973 of them `0xEC` reports) and then replayed successfully against the hardware.

### Capture procedure, for repeating it

USBPcap's driver only exposes `\.\USBPcapN` after a reboot following installation. The
controller hangs off root hub `USB\ROOT_HUB30\4&2fd48294&0&0`, which is `USBPcap1`.

```
USBPcapCMD.exe -d \.\USBPcap1 -o capture.pcap -A
```

The file is classic libpcap, not pcapng: 24-byte global header, then per packet a 16-byte
record header followed by the USBPcap pseudo-header (`headerLen` at 0, `transfer` at 22,
`dataLength` at 23) and, for control transfers, the 8-byte setup packet before the payload.

### Command vocabulary

| Report | Meaning |
|---|---|
| `EC 82` → `EC 02` | firmware string; this board answers `ULA3-AR32-0309` |
| `EC B0` → `EC 30` | config table; three headers, `0x78` = 120 LEDs each |
| `EC 35 01 00 00 <mode>` | select mode. `0x05` while configuring, `0xFF` = direct |
| `EC 36 00 <mask> 00 …` | unlock a header. mask `0x10`/`0x20`/`0x40`, marker `0x71` at byte 17/20/23 |
| `EC 38 01 01` / `EC 38 00 01` | start / stop the firmware effect engine |
| `EC 40 <channel> <offset> <count>` + RGB triples | colours, at most 20 per report |
| `EC 3F 55` | persist to flash; only needed to survive a power cycle |

Hand-over sequence, once: for each of the three headers `EC 35 …05` then `EC 36 …`; then
`EC 38 01 01`, `EC 38 00 01`; then `EC 35 …FF` once per header. After that, stream `EC 40`
reports only.

### Two traps that cost a whole evening

- **`EC 35 …FF` is a hand-over, not a frame header.** The vendor sends it once per header at
  hand-over. Repeating it before every channel's colours blanks the channels already written,
  so only the last channel written stays lit.
- **Bit `0x80` on the channel byte marks the last chunk** of that channel. The controller
  latches the channel on it. Without it a channel never displays; with it, no `EC 3F 55` is
  needed per frame.
- Rate matters. Armoury Crate streams ~255 reports/s. Pushing ~1700/s makes the strips
  flicker visibly — the controller cannot keep up. One frame per telemetry tick is plenty,
  and a written frame holds indefinitely once the effect engine is stopped.

### Channel map for this build

| Channel | Zone |
|---|---|
| 0 | rear fan strip |
| 1 | water block |
| 2 | front fans |
| `0x84` (channel 4, single chunk) | onboard ROG logo on the chipset, 4 LEDs |

The graphics card is **not** on this controller — its logo keeps whatever Armoury Crate last
set. It stays an NVAPI job, as the design already assumed.

### Coexistence with the vendor stack

`LightingService` streams its own frames continuously and fights ours; it also restarts
itself, and stopping it needs elevation. Verification runs therefore stop it under elevation
and restore `Automatic` afterwards. How the shipped application should handle this — stop the
service, or leave it and accept the contention — is still open.

## GPU zone: the NVIDIA Illumination API is a dead end here — 2026-08-02, evening

The card is an ASUS RTX 4070 Ti SUPER (`PCI\VEN_10DE&DEV_2689&SUBSYS_89B01043`). `nvapi64.dll`
exports every illumination entry point we need (`NvAPI_GPU_ClientIllumZonesGetInfo` 0x7FA2173A,
`…GetControl` 0x3DBF5764, `…SetControl` 0x197D065E, `…DevicesGetInfo` 0xD4C4A1F6), so the
functions resolve. They just have nothing to drive:

- `ZonesGetControl` accepts version 1 at struct size 6476 and returns `NVAPI_OK` with
  **`numIllumZones` = 0**. The card reports no illumination zones.
- `ZonesGetInfo` and `DevicesGetInfo` fault the process at every struct size tried, so our
  layout for those two is wrong — but with zero zones reported, a correct layout would
  enumerate nothing anyway.

Struct versions were found by sweeping: `MAKE_NVAPI_VERSION` packs `sizeof` into the low 16
bits, so any size the driver does not recognise comes back as `NVAPI_INCOMPATIBLE_STRUCT_VERSION`
(-9), and the one size that returns anything else is the real one.

ASUS does not wire its Ada-generation cards into NVIDIA's illumination API. Their lighting sits
on a controller reachable over the GPU's I2C bus, which is how OpenRGB drives ASUS Aura GPUs —
still NVAPI, but `NvAPI_I2CRead`/`NvAPI_I2CWrite` rather than the illumination calls. That is a
separate reverse-engineering task and it writes to a bus shared with other devices on the card,
so it needs its own decision before anyone starts.

### The GPU's i2c bus does not carry its lighting either

Read-only follow-up, no writes were issued.

- `NvAPI_I2CRead` (0x2FDE12C5) answers `NVAPI_NOT_SUPPORTED` (-104) for every struct version and
  every port: the driver retired the plain entry point.
- `NvAPI_I2CReadEx` (0x4D7B0709) is live. Sweeping the version field the same way gives the real
  sizes of `NV_I2C_INFO`: **v1 = 48, v2 = 56, v3 = 64 bytes** on x64 (the trailing padding is what
  the obvious hand-count of the fields misses).
- Scanning ports 0–15, both DDC and non-DDC, at the addresses ASUS uses for GPU lighting
  (0x29–0x2D, 0x60, 0x67): only **0x67 on port 1** acknowledges. Its register window reads
  `FF FF FF FF -- FF 94 FF 94 FF FF FF -- -- -- -- -- 0F` — a real device, but not a lighting
  controller. Address 0x67 on a graphics card is normally the voltage controller, so **nothing
  should ever be written there**.
- 0x29, the ASUS Aura GPU address, does not answer on any port.

So the card's lighting is reachable neither through NVIDIA's illumination API nor over its i2c
bus. Armoury Crate must reach it by some other path. Until that is understood, the GPU zone stays
unimplemented: `LightingFrame.Gpu` is computed and then dropped by `DirectLightingBackend`, and
the card keeps whatever colour was last set in Armoury Crate.

### How Armoury Crate reaches the card, and why we cannot follow it yet

The chain on disk, all under `C:\Program Files\ASUS\AacVGAHal\`:

`AacVgaHal_x64.dll` (`AuraVGAController`) → loads `LED_DLL_forMB_x64.dll` → `VGA_Extra_x64.dll`,
which exports the lighting API itself: `DetectControlIC`, `fnGetLedCount`, `fnSetAddrLEDColor`,
`GetLEDDeviceGenerations`, `LoadVenderDLL` → `Vendor_x64.dll`, which holds `VGA_Read_I2C` /
`VGA_Write_I2C` and imports **`nvapi_QueryInterface` plus the undocumented
`nvapi_Direct_GetMethod`**. (It also carries the AMD equivalents, `ADL2_Display_WriteAndReadI2C`.)

So ASUS does use NVAPI i2c — through a private entry point that hands out internal driver methods,
not through `NvAPI_I2CReadEx`. That matches what the bus scan shows: 32 port ids, DDC and non-DDC,
driver-chosen ports, the whole 0x08–0x77 address range, both with and without a register byte —
only 0x67 on port 1 ever acknowledges, and that is the voltage controller.

Two routes remain, and they cost very differently:

1. **Call ASUS's own exports.** `VGA_Extra_x64.dll` exposes `DetectControlIC`, `fnGetLedCount` and
   `fnSetAddrLEDColor` directly. Three signatures to work out, and the four DLLs stay on disk — but
   no ASUS service or Armoury Crate runs. `AacVga_UserApp_x64.exe` next to them is ASUS's own
   standalone tester, which suggests the chain works without the service.
2. **Trace the private path.** Inject a hook on `nvapi_QueryInterface` / `nvapi_Direct_GetMethod`
   inside `AacVga_UserApp_x64.exe`, log the i2c arguments, then reimplement natively. No ASUS files
   at the end, but this is an injector plus hook library, and `Vendor_x64.dll` imports WINTRUST and
   CRYPT32, so it may verify what it is running under.

### Route 1 works: the card is driven through ASUS's own library

`VGA_Extra_x64.dll`, loaded straight from `C:\Program Files\ASUS\AacVGAHal`, drives the card with
no ASUS service running. The sequence and the signatures, recovered from the disassembly and then
confirmed against the hardware:

```
int  LoadVenderDLL(void)                                  -> 1
int  DetectControlIC(int card)                            -> 1
int  fnGetLedCount(int card, int zone, int* count)        -> 1, count = 4
byte fnSetAddrLEDColor(int card, uint32* colors, int count, int zone)
```

The colour is one dword per LED, split low byte first, so `R | G<<8 | B<<16`. This card has one
zone of four LEDs. `fnGet_GPUType(int)` faults — its real signature is something else, and it is
not needed.

Live: front blue, water block green, rear fan red, ROG logo white, card yellow, all from one
`ApplyAsync`.

### The controller's own configuration, as a restore point

Read from this board with `EC B0` after Armoury Crate was uninstalled, so it is what the
controller holds in flash today:

```
30 00 00 1E 9F 03 | 01 00 00 78 3C 00 | 01 00 00 78 3C 00 | 01 00 00 78 3C 00 | 00 …
```

Byte 0 echoes the reply command (`0x30`), then three identical six-byte descriptors, one per
addressable header: `0x78` = 120 LEDs each, Gen1. Firmware reports `ULA3-AR32-0309`.

This is worth keeping because the header generation and LED count are set **only** from Armoury
Crate, and that is gone. Reading the table still works — `AuraController.ReadConfigTable` does it
with no vendor software present — but the write side was never captured: nobody toggled Gen1/Gen2
while USBPcap was recording, and by the time it mattered the vendor software was uninstalled.
That was an avoidable miss; the capture window was open for hours.

If the configuration ever has to change (different strips, a different LED count, Gen2 devices),
the write command is very likely in the `0x36` family the hand-over sequence already uses. Probing
for it is bounded work rather than a gamble, because the bytes above are a known-good state to
return to.
