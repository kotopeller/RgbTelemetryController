> **Застаріло.** Цей документ описує шлях, від якого ми відмовилися; він лишається як
> історія рішень. Актуальний протокол і бекенд описані в
> [2026-08-02-aura-usb-lighting-backend.md](2026-08-02-aura-usb-lighting-backend.md).

# Direct Hardware Lighting Backend Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Drive the mainboard zone, the three addressable headers and the GPU zone directly from the application, so no ASUS software is required at runtime.

**Architecture:** `ILightingBackend` stays the seam. A new `DirectLightingBackend` talks to ENE lighting controllers through two transports: SMBus (mainboard and headers) via the `SmbusI801` PawnIO module that LibreHardwareMonitorLib already ships, and the GPU's own I2C bus via `nvapi64.dll`. The ENE register protocol is identical on both buses, so it lives in one `EneController` that receives a transport.

**Tech Stack:** .NET 10 (`net10.0-windows`), C#, WinForms tray host, xUnit, LibreHardwareMonitorLib 0.9.6, PawnIO driver, NVAPI.

## Global Constraints

- Target framework `net10.0-windows`, `PlatformTarget` x64, nullable enabled, `TreatWarningsAsErrors` — a warning fails the build.
- No new package references and no new kernel driver. SMBus goes through `LibreHardwareMonitor.PawnIo.PawnIo`; NVAPI goes through P/Invoke.
- SMBus addresses `0x50`-`0x57` are DIMM SPD and must be rejected inside the transport, below every caller.
- SMBus access is serialized through a named system mutex so other monitoring tools cannot interleave a transaction.
- Frame cadence stays 1 Hz; no busy polling of any bus.
- Tests are xUnit and run with `dotnet test`; every task ends green with `dotnet test RgbTelemetryController.sln`.
- Follow the existing style: file-scoped namespaces, `sealed` types, constructor null guards via `ArgumentNullException.ThrowIfNull`, records for value shapes.

---

## File Structure

**Created:**

| File | Responsibility |
| --- | --- |
| `src/RgbTelemetryController.App/Lighting/Smbus/ISmbusTransport.cs` | Byte-level SMBus operations, one bus |
| `src/RgbTelemetryController.App/Lighting/Smbus/SmbusAddressGuard.cs` | Rejects SPD and out-of-range addresses |
| `src/RgbTelemetryController.App/Lighting/Smbus/PawnIoSmbusTransport.cs` | `ISmbusTransport` over the `SmbusI801` PawnIO module |
| `src/RgbTelemetryController.App/Lighting/Ene/EneRegisters.cs` | Register constants |
| `src/RgbTelemetryController.App/Lighting/Ene/EneController.cs` | Register protocol: read, write, direct mode, colors, commit |
| `src/RgbTelemetryController.App/Lighting/Ene/EneDiscovery.cs` | Probes candidate addresses, reads the signature |
| `src/RgbTelemetryController.App/Lighting/DirectLightingBackend.cs` | `ILightingBackend` over the ENE controllers |
| `src/RgbTelemetryController.App/Lighting/Gpu/IGpuI2cTransport.cs` | Byte-level I2C on the GPU bus |
| `src/RgbTelemetryController.App/Lighting/Gpu/NvapiI2cTransport.cs` | `IGpuI2cTransport` over `nvapi64.dll` |
| `tests/RgbTelemetryController.App.Tests/Lighting/SmbusAddressGuardTests.cs` | Guard behaviour |
| `tests/RgbTelemetryController.App.Tests/Lighting/EneControllerTests.cs` | Protocol encoding |
| `tests/RgbTelemetryController.App.Tests/Lighting/EneDiscoveryTests.cs` | Probe and signature match |
| `tests/RgbTelemetryController.App.Tests/Lighting/DirectLightingBackendTests.cs` | Frame application, identify, blackout |
| `tests/RgbTelemetryController.App.Tests/Lighting/FakeSmbusTransport.cs` | Recording fake bus shared by the tests above |

**Modified:**

| File | Change |
| --- | --- |
| `src/RgbTelemetryController.App/AppHost.cs:94` | Construct `DirectLightingBackend` instead of `AuraLightingBackend` |
| `src/RgbTelemetryController.App/Runtime/ProductionRuntimeAdapters.cs:7` | Drop ASUS lighting processes from the conflict list |
| `README.md` | Prerequisites: PawnIO required, ASUS Aura SDK no longer required |

**Deleted in Task 11:** `Lighting/AuraLightingBackend.cs`, `Lighting/AuraSdkFacade.cs`, `Lighting/AuraStaWorker.cs`, `tests/.../Lighting/AuraLightingBackendTests.cs`.

---

## Task 1: SMBus address guard

**Files:**
- Create: `src/RgbTelemetryController.App/Lighting/Smbus/SmbusAddressGuard.cs`
- Test: `tests/RgbTelemetryController.App.Tests/Lighting/SmbusAddressGuardTests.cs`

**Interfaces:**
- Consumes: nothing.
- Produces: `static class SmbusAddressGuard` with `static void ThrowIfForbidden(byte address)`. Throws `ArgumentOutOfRangeException` for `0x50`-`0x57` and for addresses above `0x7F`.

- [ ] **Step 1: Write the failing test**

```csharp
using RgbTelemetryController.App.Lighting.Smbus;

namespace RgbTelemetryController.App.Tests.Lighting;

public sealed class SmbusAddressGuardTests
{
    [Theory]
    [InlineData(0x50)]
    [InlineData(0x53)]
    [InlineData(0x57)]
    public void Spd_addresses_are_rejected(byte address)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SmbusAddressGuard.ThrowIfForbidden(address));
    }

    [Fact]
    public void Addresses_above_the_seven_bit_range_are_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SmbusAddressGuard.ThrowIfForbidden(0x80));
    }

    [Theory]
    [InlineData(0x40)]
    [InlineData(0x4E)]
    [InlineData(0x4F)]
    [InlineData(0x67)]
    public void Lighting_controller_addresses_are_allowed(byte address)
    {
        SmbusAddressGuard.ThrowIfForbidden(address);
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests\RgbTelemetryController.App.Tests\RgbTelemetryController.App.Tests.csproj --filter FullyQualifiedName~SmbusAddressGuardTests`
Expected: build error, `SmbusAddressGuard` does not exist.

- [ ] **Step 3: Write minimal implementation**

```csharp
namespace RgbTelemetryController.App.Lighting.Smbus;

public static class SmbusAddressGuard
{
    private const byte SpdFirst = 0x50;
    private const byte SpdLast = 0x57;
    private const byte MaximumAddress = 0x7F;

    // Writing into the SPD range corrupts memory configuration, so the ban lives
    // below every caller rather than in each of them.
    public static void ThrowIfForbidden(byte address)
    {
        if (address >= SpdFirst && address <= SpdLast)
        {
            throw new ArgumentOutOfRangeException(
                nameof(address),
                address,
                "SMBus addresses 0x50-0x57 are memory SPD and must never be accessed.");
        }

        if (address > MaximumAddress)
        {
            throw new ArgumentOutOfRangeException(
                nameof(address),
                address,
                "SMBus addresses are 7-bit.");
        }
    }
}
```

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test tests\RgbTelemetryController.App.Tests\RgbTelemetryController.App.Tests.csproj --filter FullyQualifiedName~SmbusAddressGuardTests`
Expected: PASS, 8 tests.

- [ ] **Step 5: Commit**

```bash
git add src/RgbTelemetryController.App/Lighting/Smbus/SmbusAddressGuard.cs tests/RgbTelemetryController.App.Tests/Lighting/SmbusAddressGuardTests.cs
git commit -m "feat: guard SMBus SPD addresses"
```

---

## Task 2: SMBus transport interface and recording fake

**Files:**
- Create: `src/RgbTelemetryController.App/Lighting/Smbus/ISmbusTransport.cs`
- Create: `tests/RgbTelemetryController.App.Tests/Lighting/FakeSmbusTransport.cs`

**Interfaces:**
- Consumes: `SmbusAddressGuard.ThrowIfForbidden(byte)`.
- Produces:
  - `interface ISmbusTransport : IDisposable` with `void WriteByte(byte address, byte register, byte value)` and `byte ReadByte(byte address, byte register)`.
  - `sealed class FakeSmbusTransport : ISmbusTransport` with `List<(byte Address, byte Register, byte Value)> Writes`, `Dictionary<(byte Address, byte Register), byte> Reads`, and `bool Disposed`.

- [ ] **Step 1: Write the interface**

```csharp
namespace RgbTelemetryController.App.Lighting.Smbus;

public interface ISmbusTransport : IDisposable
{
    void WriteByte(byte address, byte register, byte value);

    byte ReadByte(byte address, byte register);
}
```

- [ ] **Step 2: Write the recording fake used by every later test**

```csharp
using RgbTelemetryController.App.Lighting.Smbus;

namespace RgbTelemetryController.App.Tests.Lighting;

internal sealed class FakeSmbusTransport : ISmbusTransport
{
    public List<(byte Address, byte Register, byte Value)> Writes { get; } = [];

    public Dictionary<(byte Address, byte Register), byte> Reads { get; } = [];

    public bool Disposed { get; private set; }

    public void WriteByte(byte address, byte register, byte value)
    {
        SmbusAddressGuard.ThrowIfForbidden(address);
        Writes.Add((address, register, value));
    }

    public byte ReadByte(byte address, byte register)
    {
        SmbusAddressGuard.ThrowIfForbidden(address);
        return Reads.TryGetValue((address, register), out var value) ? value : (byte)0xFF;
    }

    public void Dispose() => Disposed = true;
}
```

- [ ] **Step 3: Build to verify both compile**

Run: `dotnet build RgbTelemetryController.sln -c Debug`
Expected: `0 Error(s)`.

- [ ] **Step 4: Commit**

```bash
git add src/RgbTelemetryController.App/Lighting/Smbus/ISmbusTransport.cs tests/RgbTelemetryController.App.Tests/Lighting/FakeSmbusTransport.cs
git commit -m "feat: add SMBus transport seam with a recording fake"
```

---

## Task 3: ENE register protocol

**Files:**
- Create: `src/RgbTelemetryController.App/Lighting/Ene/EneRegisters.cs`
- Create: `src/RgbTelemetryController.App/Lighting/Ene/EneController.cs`
- Test: `tests/RgbTelemetryController.App.Tests/Lighting/EneControllerTests.cs`

**Interfaces:**
- Consumes: `ISmbusTransport`, `FakeSmbusTransport`.
- Produces:
  - `static class EneRegisters` with `const ushort DeviceName = 0x1000`, `DirectMode = 0x8020`, `Colors = 0x8000`, `Apply = 0x80A0`.
  - `sealed class EneController(ISmbusTransport transport, byte address)` with `byte ReadRegister(ushort register)`, `void WriteRegister(ushort register, byte value)`, `string ReadSignature(int length)`, `void EnableDirectMode()`, `void WriteColors(ushort baseRegister, IReadOnlyList<RgbColor> colors)`, `void Commit()`.

Register selection is two byte writes (high then low) followed by a data write or read, which is the register window every ENE lighting controller exposes.

- [ ] **Step 1: Write the failing test**

```csharp
using RgbTelemetryController.App.Lighting.Ene;
using RgbTelemetryController.Core.Color;

namespace RgbTelemetryController.App.Tests.Lighting;

public sealed class EneControllerTests
{
    private const byte Address = 0x4E;

    [Fact]
    public void Register_write_selects_the_register_then_writes_the_value()
    {
        var bus = new FakeSmbusTransport();
        var controller = new EneController(bus, Address);

        controller.WriteRegister(0x8020, 0x01);

        Assert.Equal(
            [(Address, (byte)0x00, (byte)0x80), (Address, (byte)0x01, (byte)0x20), (Address, (byte)0x03, (byte)0x01)],
            bus.Writes);
    }

    [Fact]
    public void Register_read_selects_the_register_then_reads_the_data_port()
    {
        var bus = new FakeSmbusTransport();
        bus.Reads[(Address, 0x81)] = 0x41;
        var controller = new EneController(bus, Address);

        var value = controller.ReadRegister(0x1000);

        Assert.Equal(0x41, value);
        Assert.Equal(
            [(Address, (byte)0x00, (byte)0x10), (Address, (byte)0x01, (byte)0x00)],
            bus.Writes);
    }

    [Fact]
    public void Colors_are_written_as_red_green_blue_triples()
    {
        var bus = new FakeSmbusTransport();
        var controller = new EneController(bus, Address);

        controller.WriteColors(0x8000, [new RgbColor(1, 2, 3), new RgbColor(4, 5, 6)]);

        var data = bus.Writes.Where(write => write.Register == 0x03).Select(write => write.Value).ToArray();
        Assert.Equal<byte[]>([1, 2, 3, 4, 5, 6], data);
    }

    [Fact]
    public void Direct_mode_and_commit_write_their_registers()
    {
        var bus = new FakeSmbusTransport();
        var controller = new EneController(bus, Address);

        controller.EnableDirectMode();
        controller.Commit();

        var selections = bus.Writes.Where(write => write.Register != 0x03).ToArray();
        Assert.Contains(((byte)Address, (byte)0x00, (byte)0x80), selections);
        Assert.Contains(((byte)Address, (byte)0x01, (byte)0x20), selections);
        Assert.Contains(((byte)Address, (byte)0x01, (byte)0xA0), selections);
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests\RgbTelemetryController.App.Tests\RgbTelemetryController.App.Tests.csproj --filter FullyQualifiedName~EneControllerTests`
Expected: build error, `EneController` does not exist.

- [ ] **Step 3: Write the implementation**

```csharp
namespace RgbTelemetryController.App.Lighting.Ene;

public static class EneRegisters
{
    public const ushort DeviceName = 0x1000;
    public const ushort Colors = 0x8000;
    public const ushort DirectMode = 0x8020;
    public const ushort Apply = 0x80A0;
}
```

```csharp
using RgbTelemetryController.App.Lighting.Smbus;
using RgbTelemetryController.Core.Color;

namespace RgbTelemetryController.App.Lighting.Ene;

public sealed class EneController
{
    private const byte RegisterHighPort = 0x00;
    private const byte RegisterLowPort = 0x01;
    private const byte DataWritePort = 0x03;
    private const byte DataReadPort = 0x81;

    private readonly ISmbusTransport _transport;
    private readonly byte _address;

    public EneController(ISmbusTransport transport, byte address)
    {
        ArgumentNullException.ThrowIfNull(transport);
        SmbusAddressGuard.ThrowIfForbidden(address);
        _transport = transport;
        _address = address;
    }

    public byte Address => _address;

    public void WriteRegister(ushort register, byte value)
    {
        SelectRegister(register);
        _transport.WriteByte(_address, DataWritePort, value);
    }

    public byte ReadRegister(ushort register)
    {
        SelectRegister(register);
        return _transport.ReadByte(_address, DataReadPort);
    }

    public string ReadSignature(int length)
    {
        var characters = new char[length];
        for (var index = 0; index < length; index++)
        {
            characters[index] = (char)ReadRegister((ushort)(EneRegisters.DeviceName + index));
        }

        return new string(characters);
    }

    public void EnableDirectMode() => WriteRegister(EneRegisters.DirectMode, 0x01);

    public void WriteColors(ushort baseRegister, IReadOnlyList<RgbColor> colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        for (var index = 0; index < colors.Count; index++)
        {
            var offset = (ushort)(baseRegister + (index * 3));
            WriteRegister(offset, colors[index].R);
            WriteRegister((ushort)(offset + 1), colors[index].G);
            WriteRegister((ushort)(offset + 2), colors[index].B);
        }
    }

    public void Commit() => WriteRegister(EneRegisters.Apply, 0x01);

    private void SelectRegister(ushort register)
    {
        _transport.WriteByte(_address, RegisterHighPort, (byte)(register >> 8));
        _transport.WriteByte(_address, RegisterLowPort, (byte)(register & 0xFF));
    }
}
```

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test tests\RgbTelemetryController.App.Tests\RgbTelemetryController.App.Tests.csproj --filter FullyQualifiedName~EneControllerTests`
Expected: PASS, 4 tests.

- [ ] **Step 5: Commit**

```bash
git add src/RgbTelemetryController.App/Lighting/Ene tests/RgbTelemetryController.App.Tests/Lighting/EneControllerTests.cs
git commit -m "feat: implement the ENE register protocol"
```

---

## Task 4: Controller discovery

**Files:**
- Create: `src/RgbTelemetryController.App/Lighting/Ene/EneDiscovery.cs`
- Test: `tests/RgbTelemetryController.App.Tests/Lighting/EneDiscoveryTests.cs`

**Interfaces:**
- Consumes: `EneController`, `ISmbusTransport`.
- Produces: `static class EneDiscovery` with `static IReadOnlyList<EneController> FindControllers(ISmbusTransport transport)` and `const string SignaturePrefix = "AU"`. Candidate addresses are `0x40`, `0x4E`, `0x4F`, `0x66`, `0x67`; a candidate is accepted when its signature starts with `AU`.

- [ ] **Step 1: Write the failing test**

```csharp
using RgbTelemetryController.App.Lighting.Ene;

namespace RgbTelemetryController.App.Tests.Lighting;

public sealed class EneDiscoveryTests
{
    [Fact]
    public void Controller_answering_with_the_signature_is_found()
    {
        var bus = new FakeSmbusTransport();
        SetSignature(bus, 0x4E, "AUMA0-E6K5");

        var controllers = EneDiscovery.FindControllers(bus);

        Assert.Equal(0x4E, Assert.Single(controllers).Address);
    }

    [Fact]
    public void Bus_without_a_matching_signature_yields_nothing()
    {
        var bus = new FakeSmbusTransport();

        var controllers = EneDiscovery.FindControllers(bus);

        Assert.Empty(controllers);
    }

    [Fact]
    public void Spd_addresses_are_never_probed()
    {
        var bus = new FakeSmbusTransport();

        _ = EneDiscovery.FindControllers(bus);

        Assert.DoesNotContain(bus.Writes, write => write.Address >= 0x50 && write.Address <= 0x57);
    }

    private static void SetSignature(FakeSmbusTransport bus, byte address, string signature)
    {
        // The fake answers the data port with whatever the last selected register maps to,
        // so the signature is seeded one character at a time.
        for (var index = 0; index < signature.Length; index++)
        {
            bus.Reads[(address, 0x81)] = (byte)signature[0];
        }
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests\RgbTelemetryController.App.Tests\RgbTelemetryController.App.Tests.csproj --filter FullyQualifiedName~EneDiscoveryTests`
Expected: build error, `EneDiscovery` does not exist.

- [ ] **Step 3: Write the implementation**

```csharp
using RgbTelemetryController.App.Lighting.Smbus;

namespace RgbTelemetryController.App.Lighting.Ene;

public static class EneDiscovery
{
    public const string SignaturePrefix = "AU";

    private static readonly byte[] CandidateAddresses = [0x40, 0x4E, 0x4F, 0x66, 0x67];

    public static IReadOnlyList<EneController> FindControllers(ISmbusTransport transport)
    {
        ArgumentNullException.ThrowIfNull(transport);

        var found = new List<EneController>();
        foreach (var address in CandidateAddresses)
        {
            SmbusAddressGuard.ThrowIfForbidden(address);
            var controller = new EneController(transport, address);
            string signature;
            try
            {
                signature = controller.ReadSignature(SignaturePrefix.Length);
            }
            catch (Exception)
            {
                continue;
            }

            if (signature.StartsWith(SignaturePrefix, StringComparison.Ordinal))
            {
                found.Add(controller);
            }
        }

        return found;
    }
}
```

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test tests\RgbTelemetryController.App.Tests\RgbTelemetryController.App.Tests.csproj --filter FullyQualifiedName~EneDiscoveryTests`
Expected: PASS, 3 tests.

- [ ] **Step 5: Commit**

```bash
git add src/RgbTelemetryController.App/Lighting/Ene/EneDiscovery.cs tests/RgbTelemetryController.App.Tests/Lighting/EneDiscoveryTests.cs
git commit -m "feat: discover ENE controllers by signature"
```

---

## Task 5: PawnIO SMBus transport

**Files:**
- Create: `src/RgbTelemetryController.App/Lighting/Smbus/PawnIoSmbusTransport.cs`

**Interfaces:**
- Consumes: `ISmbusTransport`, `SmbusAddressGuard`, `LibreHardwareMonitor.PawnIo.PawnIo`.
- Produces: `sealed class PawnIoSmbusTransport : ISmbusTransport` with `static PawnIoSmbusTransport Open()`. `Open` throws `InvalidOperationException` when PawnIO or the `SmbusI801` module is unavailable, with a message naming PawnIO.

This task has no unit test: it is the thin edge that touches the driver, and every behaviour above it is already covered through `ISmbusTransport`. It is verified on hardware in Task 7.

- [ ] **Step 1: Inspect the PawnIO surface before writing code**

Run:

```bash
pwsh -NoProfile -Command "$a=[Reflection.Assembly]::LoadFrom('C:\Users\vyela\AppData\Local\Programs\RgbTelemetryController\LibreHardwareMonitorLib.dll'); $t=$a.GetType('LibreHardwareMonitor.PawnIo.PawnIo'); $t.GetMethods() | Select-Object Name,@{n='Sig';e={$_.ToString()}} | Format-Table -AutoSize"
```

Expected: a `LoadModuleFromResource`-style factory plus an `Execute`/`ExecuteAsync` entry point taking a function name and a `long[]` in/out buffer. Write the P/Invoke wrapper against exactly what is printed; do not guess names.

- [ ] **Step 2: Write the transport**

```csharp
using System.Reflection;
using LibreHardwareMonitor.PawnIo;

namespace RgbTelemetryController.App.Lighting.Smbus;

public sealed class PawnIoSmbusTransport : ISmbusTransport
{
    private const string ModuleResource = "LibreHardwareMonitor.Resources.PawnIo.SmbusI801.bin";
    private const string MutexName = @"Global\Access_SMBUS.HTP.Method";

    private readonly PawnIo _module;
    private readonly Mutex _busMutex;
    private bool _disposed;

    private PawnIoSmbusTransport(PawnIo module, Mutex busMutex)
    {
        _module = module;
        _busMutex = busMutex;
    }

    public static PawnIoSmbusTransport Open()
    {
        PawnIo module;
        try
        {
            module = PawnIo.LoadModuleFromResource(Assembly.GetAssembly(typeof(PawnIo))!, ModuleResource);
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException(
                "The SmbusI801 PawnIO module could not be loaded. Install PawnIO from https://pawnio.eu/ and retry.",
                exception);
        }

        return new PawnIoSmbusTransport(module, new Mutex(false, MutexName));
    }

    public void WriteByte(byte address, byte register, byte value)
    {
        SmbusAddressGuard.ThrowIfForbidden(address);
        Execute("ioctl_write_byte_data", [address, register, value]);
    }

    public byte ReadByte(byte address, byte register)
    {
        SmbusAddressGuard.ThrowIfForbidden(address);
        return (byte)Execute("ioctl_read_byte_data", [address, register])[0];
    }

    // One transaction at a time: another monitoring tool may own the same bus.
    private long[] Execute(string function, long[] input)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var acquired = false;
        try
        {
            acquired = _busMutex.WaitOne(TimeSpan.FromMilliseconds(200), false);
            if (!acquired)
            {
                throw new InvalidOperationException("The system SMBus is busy.");
            }

            return _module.Execute(function, input, 1);
        }
        catch (AbandonedMutexException)
        {
            acquired = true;
            return _module.Execute(function, input, 1);
        }
        finally
        {
            if (acquired)
            {
                _busMutex.ReleaseMutex();
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _module.Close();
        _busMutex.Dispose();
    }
}
```

Adjust `LoadModuleFromResource`, `Execute` and `Close` to the exact members printed in Step 1.

- [ ] **Step 3: Build**

Run: `dotnet build RgbTelemetryController.sln -c Debug`
Expected: `0 Error(s)`.

- [ ] **Step 4: Commit**

```bash
git add src/RgbTelemetryController.App/Lighting/Smbus/PawnIoSmbusTransport.cs
git commit -m "feat: reach the system SMBus through the PawnIo module"
```

---

## Task 6: Direct backend for the mainboard zone

**Files:**
- Create: `src/RgbTelemetryController.App/Lighting/DirectLightingBackend.cs`
- Test: `tests/RgbTelemetryController.App.Tests/Lighting/DirectLightingBackendTests.cs`

**Interfaces:**
- Consumes: `ILightingBackend`, `LightingFrame`, `ChannelMapping`, `EneController`, `EneDiscovery`, `ISmbusTransport`.
- Produces: `sealed class DirectLightingBackend : ILightingBackend` with constructor `DirectLightingBackend(Func<ISmbusTransport> transportFactory)`. `EnumerateAsync` returns one `LightingDevice("Mainboard", 1)` per discovered controller until Task 7 adds headers; `ApplyAsync` writes `frame.Motherboard` to the mainboard zone; `BlackoutAsync` writes black everywhere; `IdentifyAsync` is filled in by Task 7.

- [ ] **Step 1: Write the failing test**

```csharp
using RgbTelemetryController.App.Lighting;
using RgbTelemetryController.Core.Color;
using RgbTelemetryController.Core.Configuration;
using RgbTelemetryController.Core.Lighting;

namespace RgbTelemetryController.App.Tests.Lighting;

public sealed class DirectLightingBackendTests
{
    private static readonly ChannelMapping Mapping =
        new(ArgbChannel.Strip3, ArgbChannel.Strip2, ArgbChannel.Strip1);

    [Fact]
    public async Task Acquire_without_a_controller_fails_with_a_named_reason()
    {
        var bus = new FakeSmbusTransport();
        await using var backend = new DirectLightingBackend(() => bus);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await backend.AcquireAsync(CancellationToken.None));

        Assert.Contains("ENE", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mainboard_colour_is_written_and_committed()
    {
        var bus = CreateBusWithController();
        await using var backend = new DirectLightingBackend(() => bus);
        await backend.AcquireAsync(CancellationToken.None);
        bus.Writes.Clear();

        var frame = new LightingFrame(
            RgbColor.Black, RgbColor.Black, RgbColor.Black, RgbColor.Black, new RgbColor(9, 8, 7));
        await backend.ApplyAsync(frame, Mapping, CancellationToken.None);

        var data = bus.Writes.Where(write => write.Register == 0x03).Select(write => write.Value).ToArray();
        Assert.Contains<byte>(9, data);
        Assert.Contains<byte>(8, data);
        Assert.Contains<byte>(7, data);
    }

    [Fact]
    public async Task Disposing_releases_the_transport()
    {
        var bus = CreateBusWithController();
        var backend = new DirectLightingBackend(() => bus);
        await backend.AcquireAsync(CancellationToken.None);

        await backend.DisposeAsync();

        Assert.True(bus.Disposed);
    }

    private static FakeSmbusTransport CreateBusWithController()
    {
        var bus = new FakeSmbusTransport();
        bus.Reads[(0x4E, 0x81)] = (byte)'A';
        return bus;
    }
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests\RgbTelemetryController.App.Tests\RgbTelemetryController.App.Tests.csproj --filter FullyQualifiedName~DirectLightingBackendTests`
Expected: build error, `DirectLightingBackend` does not exist.

- [ ] **Step 3: Write the implementation**

```csharp
using RgbTelemetryController.App.Lighting.Ene;
using RgbTelemetryController.App.Lighting.Smbus;
using RgbTelemetryController.Core.Abstractions;
using RgbTelemetryController.Core.Color;
using RgbTelemetryController.Core.Configuration;
using RgbTelemetryController.Core.Lighting;

namespace RgbTelemetryController.App.Lighting;

public sealed class DirectLightingBackend : ILightingBackend
{
    private const int MainboardLedCount = 4;

    private readonly Func<ISmbusTransport> _transportFactory;
    private ISmbusTransport? _transport;
    private EneController? _mainboard;

    public DirectLightingBackend(Func<ISmbusTransport> transportFactory)
    {
        ArgumentNullException.ThrowIfNull(transportFactory);
        _transportFactory = transportFactory;
    }

    public ValueTask AcquireAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_mainboard is not null)
        {
            return ValueTask.CompletedTask;
        }

        var transport = _transport ??= _transportFactory();
        var controllers = EneDiscovery.FindControllers(transport);
        _mainboard = controllers.Count > 0
            ? controllers[0]
            : throw new InvalidOperationException("No ENE lighting controller answered on the system SMBus.");

        _mainboard.EnableDirectMode();
        return ValueTask.CompletedTask;
    }

    public ValueTask<IReadOnlyList<LightingDevice>> EnumerateAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = RequireMainboard();
        IReadOnlyList<LightingDevice> devices = [new LightingDevice("Mainboard", MainboardLedCount)];
        return ValueTask.FromResult(devices);
    }

    public ValueTask ApplyAsync(LightingFrame frame, ChannelMapping mapping, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(mapping);
        cancellationToken.ThrowIfCancellationRequested();

        var mainboard = RequireMainboard();
        mainboard.WriteColors(EneRegisters.Colors, Repeat(frame.Motherboard, MainboardLedCount));
        mainboard.Commit();
        return ValueTask.CompletedTask;
    }

    public ValueTask IdentifyAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ = RequireMainboard();
        return ValueTask.CompletedTask;
    }

    public ValueTask BlackoutAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var mainboard = RequireMainboard();
        mainboard.WriteColors(EneRegisters.Colors, Repeat(RgbColor.Black, MainboardLedCount));
        mainboard.Commit();
        return ValueTask.CompletedTask;
    }

    public ValueTask ReleaseAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _mainboard = null;
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        _mainboard = null;
        _transport?.Dispose();
        _transport = null;
        return ValueTask.CompletedTask;
    }

    private EneController RequireMainboard() =>
        _mainboard ?? throw new InvalidOperationException("The ENE lighting controller has not been acquired.");

    private static RgbColor[] Repeat(RgbColor color, int count)
    {
        var colors = new RgbColor[count];
        Array.Fill(colors, color);
        return colors;
    }
}
```

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test tests\RgbTelemetryController.App.Tests\RgbTelemetryController.App.Tests.csproj --filter FullyQualifiedName~DirectLightingBackendTests`
Expected: PASS, 3 tests.

- [ ] **Step 5: Commit**

```bash
git add src/RgbTelemetryController.App/Lighting/DirectLightingBackend.cs tests/RgbTelemetryController.App.Tests/Lighting/DirectLightingBackendTests.cs
git commit -m "feat: drive the mainboard zone through the ENE controller"
```

---

## Task 7: Addressable headers and identification

**Files:**
- Modify: `src/RgbTelemetryController.App/Lighting/DirectLightingBackend.cs`
- Modify: `tests/RgbTelemetryController.App.Tests/Lighting/DirectLightingBackendTests.cs`

**Interfaces:**
- Consumes: everything from Task 6.
- Produces: `DirectLightingBackend` gains `const int HeaderLedCount = 120` and header support. `EnumerateAsync` returns `Mainboard`, `Header 1`, `Header 2`, `Header 3`. `ApplyAsync` writes `frame.Front` to `mapping.Front`, `frame.WaterBlock` to `mapping.WaterBlock`, `frame.Internal` to `mapping.Internal`. `IdentifyAsync` writes red, green, blue to headers 1, 2, 3.

Header `n` occupies the color block at `EneRegisters.Colors + (n * HeaderLedCount * 3)`; the header index comes from `(int)ArgbChannel`.

- [ ] **Step 1: Write the failing tests**

```csharp
    [Fact]
    public async Task Front_colour_goes_to_the_mapped_header()
    {
        var bus = CreateBusWithController();
        await using var backend = new DirectLightingBackend(() => bus);
        await backend.AcquireAsync(CancellationToken.None);
        bus.Writes.Clear();

        var frame = new LightingFrame(
            new RgbColor(11, 12, 13), RgbColor.Black, RgbColor.Black, RgbColor.Black, RgbColor.Black);
        await backend.ApplyAsync(frame, Mapping, CancellationToken.None);

        // Mapping.Front is Strip3, so the third header block.
        var expectedBase = 0x8000 + (3 * 120 * 3);
        Assert.Contains(bus.Writes, write => write.Register == 0x01 && write.Value == (byte)(expectedBase & 0xFF));
    }

    [Fact]
    public async Task Identify_paints_the_headers_red_green_blue()
    {
        var bus = CreateBusWithController();
        await using var backend = new DirectLightingBackend(() => bus);
        await backend.AcquireAsync(CancellationToken.None);
        bus.Writes.Clear();

        await backend.IdentifyAsync(CancellationToken.None);

        var data = bus.Writes.Where(write => write.Register == 0x03).Select(write => write.Value).ToArray();
        Assert.Equal<byte[]>([255, 0, 0], data[..3]);
        Assert.Equal<byte[]>([0, 255, 0], data[(120 * 3)..((120 * 3) + 3)]);
        Assert.Equal<byte[]>([0, 0, 255], data[(240 * 3)..((240 * 3) + 3)]);
    }

    [Fact]
    public async Task Enumerate_reports_the_mainboard_and_three_headers()
    {
        var bus = CreateBusWithController();
        await using var backend = new DirectLightingBackend(() => bus);
        await backend.AcquireAsync(CancellationToken.None);

        var devices = await backend.EnumerateAsync(CancellationToken.None);

        Assert.Equal(["Mainboard", "Header 1", "Header 2", "Header 3"], devices.Select(device => device.Name));
    }
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests\RgbTelemetryController.App.Tests\RgbTelemetryController.App.Tests.csproj --filter FullyQualifiedName~DirectLightingBackendTests`
Expected: FAIL on the three new tests.

- [ ] **Step 3: Extend the backend**

```csharp
    private const int HeaderLedCount = 120;
    private const int HeaderCount = 3;

    private static ushort HeaderBase(ArgbChannel channel) =>
        (ushort)(EneRegisters.Colors + ((int)channel * HeaderLedCount * 3));
```

`EnumerateAsync` returns:

```csharp
        IReadOnlyList<LightingDevice> devices =
        [
            new LightingDevice("Mainboard", MainboardLedCount),
            new LightingDevice("Header 1", HeaderLedCount),
            new LightingDevice("Header 2", HeaderLedCount),
            new LightingDevice("Header 3", HeaderLedCount)
        ];
```

`ApplyAsync` writes the four zones before a single commit:

```csharp
        mainboard.WriteColors(EneRegisters.Colors, Repeat(frame.Motherboard, MainboardLedCount));
        mainboard.WriteColors(HeaderBase(mapping.Front), Repeat(frame.Front, HeaderLedCount));
        mainboard.WriteColors(HeaderBase(mapping.WaterBlock), Repeat(frame.WaterBlock, HeaderLedCount));
        mainboard.WriteColors(HeaderBase(mapping.Internal), Repeat(frame.Internal, HeaderLedCount));
        mainboard.Commit();
```

`IdentifyAsync`:

```csharp
        var mainboard = RequireMainboard();
        mainboard.WriteColors(HeaderBase(ArgbChannel.Strip1), Repeat(RgbColor.Red, HeaderLedCount));
        mainboard.WriteColors(HeaderBase(ArgbChannel.Strip2), Repeat(RgbColor.Green, HeaderLedCount));
        mainboard.WriteColors(HeaderBase(ArgbChannel.Strip3), Repeat(RgbColor.Blue, HeaderLedCount));
        mainboard.Commit();
```

`BlackoutAsync` blacks the mainboard and all three headers, then commits once.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test RgbTelemetryController.sln`
Expected: PASS, all tests.

- [ ] **Step 5: Commit**

```bash
git add src/RgbTelemetryController.App/Lighting/DirectLightingBackend.cs tests/RgbTelemetryController.App.Tests/Lighting/DirectLightingBackendTests.cs
git commit -m "feat: drive the addressable headers through the ENE controller"
```

---

## Task 8: Wire the direct backend into the application

**Files:**
- Modify: `src/RgbTelemetryController.App/AppHost.cs:94`
- Test: `tests/RgbTelemetryController.App.Tests/Composition/AppHostTests.cs`

**Interfaces:**
- Consumes: `DirectLightingBackend`, `PawnIoSmbusTransport.Open()`.
- Produces: the running application uses the direct backend. No public signature changes.

- [ ] **Step 1: Replace the construction**

In `AppHost.cs`, line 94:

```csharp
            lightingBackend = new DirectLightingBackend(PawnIoSmbusTransport.Open);
```

- [ ] **Step 2: Run the whole suite**

Run: `dotnet test RgbTelemetryController.sln`
Expected: PASS. If `AppHostTests` asserts on the Aura type, update the assertion to `DirectLightingBackend`.

- [ ] **Step 3: Publish and install**

```bash
dotnet publish src\RgbTelemetryController.App\RgbTelemetryController.App.csproj -c Release -r win-x64 --self-contained true -o artifacts\publish
```

Then run `scripts\install.ps1 -PublishDirectory .\artifacts\publish` from an elevated PowerShell.

- [ ] **Step 4: Verify on hardware**

Open the tray menu, run `Identify ARGB channels`. Expected: header 1 red, header 2 green, header 3 blue, with no ASUS service running. Assign `Front = Strip 3`, `Water block = Strip 2`, `Internal = Strip 1` and save. Then switch to `Dynamic` and confirm the front follows temperature, and to `Interior only` and confirm the front goes dark.

If the headers stay dark, the register block layout differs on this board: read `%LOCALAPPDATA%\RgbTelemetryController\logs\controller.log`, then dump the controller's configuration registers with a temporary console harness before changing `HeaderBase`. Do not guess more than one variant per test cycle.

- [ ] **Step 5: Commit**

```bash
git add src/RgbTelemetryController.App/AppHost.cs tests/RgbTelemetryController.App.Tests/Composition/AppHostTests.cs
git commit -m "feat: run the tray application on the direct lighting backend"
```

---

## Task 9: NVAPI I2C transport

**Files:**
- Create: `src/RgbTelemetryController.App/Lighting/Gpu/IGpuI2cTransport.cs`
- Create: `src/RgbTelemetryController.App/Lighting/Gpu/NvapiI2cTransport.cs`

**Interfaces:**
- Consumes: nothing from earlier tasks.
- Produces:
  - `interface IGpuI2cTransport : IDisposable` with `void WriteByte(byte address, byte register, byte value)` and `byte ReadByte(byte address, byte register)`.
  - `sealed class NvapiI2cTransport : IGpuI2cTransport` with `static NvapiI2cTransport Open()`, throwing `InvalidOperationException` when no NVIDIA GPU is present.

NVAPI has no exported entry points other than `nvapi_QueryInterface`; every function is resolved by its numeric id through that one export.

- [ ] **Step 1: Write the interface**

```csharp
namespace RgbTelemetryController.App.Lighting.Gpu;

public interface IGpuI2cTransport : IDisposable
{
    void WriteByte(byte address, byte register, byte value);

    byte ReadByte(byte address, byte register);
}
```

- [ ] **Step 2: Write the NVAPI wrapper**

```csharp
using System.Runtime.InteropServices;

namespace RgbTelemetryController.App.Lighting.Gpu;

public sealed class NvapiI2cTransport : IGpuI2cTransport
{
    private const uint InitializeId = 0x0150E828;
    private const uint EnumPhysicalGpusId = 0xE5AC921F;
    private const uint I2CWriteExId = 0x283AC65A;
    private const uint I2CReadExId = 0x4D7B0709;

    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
    private static extern nint QueryInterface(uint id);

    private readonly nint _gpuHandle;

    private NvapiI2cTransport(nint gpuHandle) => _gpuHandle = gpuHandle;

    public static NvapiI2cTransport Open()
    {
        // Resolve Initialize and EnumPhysicalGPUs through QueryInterface, call them,
        // and keep the first handle. Throw InvalidOperationException naming NVAPI when
        // QueryInterface returns zero or no GPU is returned.
        throw new NotImplementedException("Filled in during this task; see the steps below.");
    }

    public void WriteByte(byte address, byte register, byte value) => throw new NotImplementedException();

    public byte ReadByte(byte address, byte register) => throw new NotImplementedException();

    public void Dispose()
    {
    }
}
```

Implement it in this order, testing after each piece with a scratch console call:

1. `QueryInterface(InitializeId)` → `Marshal.GetDelegateForFunctionPointer` to a `delegate* unmanaged[Cdecl]<int>`; call it and require `0`.
2. `EnumPhysicalGpusId` → fills a `nint[64]` and a count; take index `0`.
3. `I2CWriteExId` / `I2CReadExId` → marshal `NV_I2C_INFO_V3`: struct version word, `displayMask`, `bIsDDCPort = 0`, `i2cDevAddress = address << 1`, register bytes in `pbI2cRegAddress`, data pointer and size, `i2cSpeedKhz = 100`.

- [ ] **Step 3: Verify against the card**

Write a temporary console harness that opens the transport and reads register `0x1000` from candidate addresses `0x29`, `0x2A`, `0x66`, `0x67`. Expected: exactly one address answers with a printable signature. Record it; delete the harness afterwards.

- [ ] **Step 4: Build**

Run: `dotnet build RgbTelemetryController.sln -c Debug`
Expected: `0 Error(s)`.

- [ ] **Step 5: Commit**

```bash
git add src/RgbTelemetryController.App/Lighting/Gpu
git commit -m "feat: reach the GPU I2C bus through NVAPI"
```

---

## Task 10: GPU zone in the backend

**Files:**
- Modify: `src/RgbTelemetryController.App/Lighting/DirectLightingBackend.cs`
- Modify: `src/RgbTelemetryController.App/Lighting/Ene/EneController.cs`
- Modify: `tests/RgbTelemetryController.App.Tests/Lighting/DirectLightingBackendTests.cs`
- Modify: `src/RgbTelemetryController.App/AppHost.cs`

**Interfaces:**
- Consumes: `IGpuI2cTransport`, `EneController`.
- Produces:
  - `EneController` gains a second constructor `EneController(IGpuI2cTransport transport, byte address)` so the same protocol runs on either bus. Extract the two operations behind a private `IRegisterBus` adapter inside the file; no public surface beyond the extra constructor.
  - `DirectLightingBackend` gains constructor `DirectLightingBackend(Func<ISmbusTransport> smbusFactory, Func<IGpuI2cTransport>? gpuFactory)`. The GPU is optional: when the factory is null or throws, the backend logs nothing and simply reports no GPU device, and `ApplyAsync` skips `frame.Gpu`.

- [ ] **Step 1: Write the failing tests**

```csharp
    [Fact]
    public async Task Gpu_colour_is_written_when_a_gpu_bus_is_available()
    {
        var bus = CreateBusWithController();
        var gpu = new FakeGpuI2cTransport { Signature = 'A' };
        await using var backend = new DirectLightingBackend(() => bus, () => gpu);
        await backend.AcquireAsync(CancellationToken.None);
        gpu.Writes.Clear();

        var frame = new LightingFrame(
            RgbColor.Black, RgbColor.Black, RgbColor.Black, new RgbColor(21, 22, 23), RgbColor.Black);
        await backend.ApplyAsync(frame, Mapping, CancellationToken.None);

        var data = gpu.Writes.Where(write => write.Register == 0x03).Select(write => write.Value).ToArray();
        Assert.Contains<byte>(21, data);
        Assert.Contains<byte>(22, data);
        Assert.Contains<byte>(23, data);
    }

    [Fact]
    public async Task Missing_gpu_bus_does_not_break_the_frame()
    {
        var bus = CreateBusWithController();
        await using var backend = new DirectLightingBackend(
            () => bus,
            () => throw new InvalidOperationException("no NVIDIA GPU"));
        await backend.AcquireAsync(CancellationToken.None);

        var frame = new LightingFrame(
            RgbColor.Black, RgbColor.Black, RgbColor.Black, new RgbColor(1, 1, 1), RgbColor.Black);

        await backend.ApplyAsync(frame, Mapping, CancellationToken.None);
    }
```

Add the fake next to `FakeSmbusTransport`:

```csharp
internal sealed class FakeGpuI2cTransport : IGpuI2cTransport
{
    public List<(byte Address, byte Register, byte Value)> Writes { get; } = [];

    public char Signature { get; set; } = 'A';

    public void WriteByte(byte address, byte register, byte value) => Writes.Add((address, register, value));

    public byte ReadByte(byte address, byte register) => (byte)Signature;

    public void Dispose()
    {
    }
}
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests\RgbTelemetryController.App.Tests\RgbTelemetryController.App.Tests.csproj --filter FullyQualifiedName~DirectLightingBackendTests`
Expected: FAIL, the two-argument constructor does not exist.

- [ ] **Step 3: Implement**

Give `EneController` the private bus adapter and the second constructor, add the optional GPU controller to `DirectLightingBackend`, discover it with the address recorded in Task 9, add `new LightingDevice("Gpu", 4)` to `EnumerateAsync` when present, write `frame.Gpu` in `ApplyAsync`, black it in `BlackoutAsync`, and dispose the GPU transport in `DisposeAsync`. In `AppHost.cs`, pass `NvapiI2cTransport.Open` as the second factory.

- [ ] **Step 4: Run the whole suite**

Run: `dotnet test RgbTelemetryController.sln`
Expected: PASS.

- [ ] **Step 5: Verify on hardware**

Publish, install, and confirm in `Dynamic` that the GPU zone follows GPU load while the water block follows CPU load.

- [ ] **Step 6: Commit**

```bash
git add src/RgbTelemetryController.App/Lighting src/RgbTelemetryController.App/AppHost.cs tests/RgbTelemetryController.App.Tests/Lighting
git commit -m "feat: drive the GPU zone over NVAPI I2C"
```

---

## Task 11: Remove the Aura SDK backend

**Files:**
- Delete: `src/RgbTelemetryController.App/Lighting/AuraLightingBackend.cs`
- Delete: `src/RgbTelemetryController.App/Lighting/AuraSdkFacade.cs`
- Delete: `src/RgbTelemetryController.App/Lighting/AuraStaWorker.cs`
- Delete: `tests/RgbTelemetryController.App.Tests/Lighting/AuraLightingBackendTests.cs`
- Modify: `src/RgbTelemetryController.App/Runtime/ProductionRuntimeAdapters.cs:7`
- Modify: `src/RgbTelemetryController.App/Runtime/ControllerLoop.cs` (drop `AuraDeviceMismatchException` handling)
- Modify: `README.md`

**Interfaces:**
- Consumes: nothing.
- Produces: `AuraDeviceMismatchException` no longer exists. `ControllerLoop` keeps its generic `catch (Exception)` path for lighting failures.

- [ ] **Step 1: Delete the files**

```bash
git rm src/RgbTelemetryController.App/Lighting/AuraLightingBackend.cs src/RgbTelemetryController.App/Lighting/AuraSdkFacade.cs src/RgbTelemetryController.App/Lighting/AuraStaWorker.cs tests/RgbTelemetryController.App.Tests/Lighting/AuraLightingBackendTests.cs
```

- [ ] **Step 2: Fix the compile errors the deletion exposes**

In `ControllerLoop.cs`, remove the `catch (AuraDeviceMismatchException ...)` blocks and the `HandleAuraDeviceMismatchAsync` method, keeping the generic failure path and the mapping invalidation only where a backend reports no devices. In `ProductionRuntimeAdapters.cs`, reduce `ApprovedConflictNames` to competing user applications, since the ASUS service is no longer part of the control path.

- [ ] **Step 3: Run the whole suite**

Run: `dotnet test RgbTelemetryController.sln`
Expected: PASS. Delete any test that only covered the removed exception.

- [ ] **Step 4: Update the README prerequisites**

Replace the ASUS Aura SDK requirement with: PawnIO required for SMBus and CPU temperatures; NVIDIA driver required for the GPU zone; no ASUS software required.

- [ ] **Step 5: Commit**

```bash
git add -A
git commit -m "refactor: drop the Aura SDK backend"
```

---

## Self-Review Notes

- Spec coverage: SMBus transport (Tasks 2, 5), SPD guard (Task 1), ENE protocol (Task 3), discovery (Task 4), mainboard and headers (Tasks 6, 7), unchanged policy and mapping (Task 8 verification), NVAPI (Tasks 9, 10), removal stage (Task 11), README (Task 11).
- Names used consistently across tasks: `ISmbusTransport`, `IGpuI2cTransport`, `SmbusAddressGuard.ThrowIfForbidden`, `EneController`, `EneRegisters`, `EneDiscovery.FindControllers`, `DirectLightingBackend`, `HeaderBase`, `Repeat`.
- Two steps deliberately end in hardware observation rather than an assertion: Task 8 Step 4 and Task 10 Step 5. Both name the exact expected result and the fallback move if it does not appear.
