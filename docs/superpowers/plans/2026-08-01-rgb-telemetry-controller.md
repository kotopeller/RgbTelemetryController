> **Історичний документ.** Описує першу версію на ASUS Aura SDK, який видалений з коду.
> Актуальний опис — у [README](../../../README.md) та
> [docs/hardware-playbook.md](../../hardware-playbook.md).

# RGB Telemetry Controller Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (- [ ]) syntax for tracking.

**Goal:** Build and install a Windows tray application that independently maps live CPU/GPU telemetry to ASUS Aura lighting zones and provides persistent Dynamic, Interior only, and All off modes.

**Architecture:** A hardware-independent Core library owns gradients, telemetry state, modes, and configuration contracts. A Windows Forms App supplies LibreHardwareMonitor/NVML sensor adapters, a dedicated STA Aura SDK worker, orchestration, persistence, tray UI, conflict handling, logging, and installation scripts. Every hardware boundary is wrapped in an interface so normal tests never need the physical PC.

**Tech Stack:** .NET 10 LTS, C#, Windows Forms, xUnit, LibreHardwareMonitorLib 0.9.6, ASUS Aura SDK COM (aura.sdk.1), NVIDIA NVML P/Invoke, PowerShell.

## Global Constraints

- Target Windows x64 and net10.0-windows; publish self-contained for win-x64.
- Install the .NET 10 SDK first because this PC currently has runtimes but no SDK.
- Pin LibreHardwareMonitorLib to stable version 0.9.6.
- Use Aura SDK SwitchMode(), Enumerate(0), device Lights, device Apply(), and ReleaseControl(0).
- Execute all Aura COM calls on one dedicated STA thread.
- Never terminate iCUE, AURA, Armoury Crate, HWiNFO, or another third-party process automatically.
- Sample once per second, hold a missing metric for 10 seconds, and require two consecutive valid samples for recovery.
- Use an EMA time constant of 1.5 seconds; bypass smoothing at the red threshold.
- Temperature stops: 35°C Blue, 50°C Green, 70°C Yellow, 85°C Red.
- Load stops: 10% Green, 50% Yellow, 90% Red.
- Store configuration and bounded logs under %LOCALAPPDATA%\RgbTelemetryController.
- Run one interactive per-user instance from a highest-privilege Scheduled Task at logon; do not install a service.
- Runtime operation must not require network access.
- Logs exclude usernames, serial numbers, network addresses, file inventories, and unrelated system data.
- Apply TDD to behavioral code and commit after every independently reviewable task.

## References

- LibreHardwareMonitor 0.9.6: https://www.nuget.org/packages/LibreHardwareMonitorLib/0.9.6
- LibreHardwareMonitor API/frameworks: https://github.com/LibreHardwareMonitor/LibreHardwareMonitor
- .NET support policy: https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core
- NVIDIA NVML queries: https://docs.nvidia.com/deploy/nvml-api/group__nvmlDeviceQueries.html
- Approved design: docs/superpowers/specs/2026-08-01-rgb-telemetry-controller-design.md

## File Map

~~~text
RgbTelemetryController.sln
Directory.Build.props
.gitignore
README.md
src/
  RgbTelemetryController.Core/
    Abstractions/IHardwareTelemetrySource.cs
    Abstractions/ILightingBackend.cs
    Color/DefaultGradients.cs
    Color/RgbColor.cs
    Color/PiecewiseGradient.cs
    Configuration/ControllerConfig.cs
    Lighting/LightingFrame.cs
    Lighting/LightingPolicy.cs
    Lighting/OperatingMode.cs
    Telemetry/MetricTracker.cs
    Telemetry/RawTelemetry.cs
    Telemetry/TelemetryColorPolicy.cs
  RgbTelemetryController.App/
    Program.cs
    AppHost.cs
    Configuration/JsonConfigStore.cs
    Infrastructure/RollingFileLog.cs
    Lighting/AuraLightingBackend.cs
    Lighting/AuraSdkFacade.cs
    Lighting/AuraStaWorker.cs
    Runtime/ConflictDetector.cs
    Runtime/ControllerLoop.cs
    Runtime/SingleInstanceGuard.cs
    Sensors/LibreHardwareTelemetrySource.cs
    Sensors/NvmlClient.cs
    Sensors/TelemetrySensorSelector.cs
    Tray/ChannelMappingDialog.cs
    Tray/ChannelMappingValidator.cs
    Tray/TrayApplicationContext.cs
tests/
  RgbTelemetryController.Core.Tests/
  RgbTelemetryController.App.Tests/
scripts/
  install.ps1
  uninstall.ps1
~~~

Core stays pure. App files each own one external boundary. ControllerLoop coordinates interfaces but contains no COM, sensor-selection, JSON, or UI implementation.

---

### Task 1: Install the toolchain and scaffold the solution

**Files:**
- Create: .gitignore
- Create: Directory.Build.props
- Create: RgbTelemetryController.sln
- Create: src/RgbTelemetryController.Core/RgbTelemetryController.Core.csproj
- Create: src/RgbTelemetryController.App/RgbTelemetryController.App.csproj
- Create: tests/RgbTelemetryController.Core.Tests/RgbTelemetryController.Core.Tests.csproj
- Create: tests/RgbTelemetryController.App.Tests/RgbTelemetryController.App.Tests.csproj

**Interfaces:**
- Consumes: .NET 10 SDK.
- Produces: Core, App, Core.Tests, and App.Tests projects with correct references.

- [ ] **Step 1: Install and verify the SDK**

Run in elevated PowerShell:

~~~powershell
winget install --id Microsoft.DotNet.SDK.10 --exact --source winget --accept-package-agreements --accept-source-agreements
dotnet --version
~~~

Expected: installation succeeds and the version begins with 10.

- [ ] **Step 2: Scaffold projects and references**

~~~powershell
dotnet new sln --format sln -n RgbTelemetryController
dotnet new classlib -n RgbTelemetryController.Core -o src/RgbTelemetryController.Core --framework net10.0
dotnet new winforms -n RgbTelemetryController.App -o src/RgbTelemetryController.App --framework net10.0
dotnet new xunit -n RgbTelemetryController.Core.Tests -o tests/RgbTelemetryController.Core.Tests --framework net10.0
dotnet new xunit -n RgbTelemetryController.App.Tests -o tests/RgbTelemetryController.App.Tests --framework net10.0
dotnet sln RgbTelemetryController.sln add src/RgbTelemetryController.Core/RgbTelemetryController.Core.csproj
dotnet sln RgbTelemetryController.sln add src/RgbTelemetryController.App/RgbTelemetryController.App.csproj
dotnet sln RgbTelemetryController.sln add tests/RgbTelemetryController.Core.Tests/RgbTelemetryController.Core.Tests.csproj
dotnet sln RgbTelemetryController.sln add tests/RgbTelemetryController.App.Tests/RgbTelemetryController.App.Tests.csproj
dotnet add src/RgbTelemetryController.App/RgbTelemetryController.App.csproj reference src/RgbTelemetryController.Core/RgbTelemetryController.Core.csproj
dotnet add tests/RgbTelemetryController.Core.Tests/RgbTelemetryController.Core.Tests.csproj reference src/RgbTelemetryController.Core/RgbTelemetryController.Core.csproj
dotnet add tests/RgbTelemetryController.App.Tests/RgbTelemetryController.App.Tests.csproj reference src/RgbTelemetryController.App/RgbTelemetryController.App.csproj
dotnet add src/RgbTelemetryController.App/RgbTelemetryController.App.csproj package LibreHardwareMonitorLib --version 0.9.6
~~~

Expected: every command succeeds and restore completes.

- [ ] **Step 3: Lock compiler and platform settings**

Create Directory.Build.props:

~~~xml
<Project>
  <PropertyGroup>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <LangVersion>latest</LangVersion>
  </PropertyGroup>
</Project>
~~~

Set App to OutputType WinExe, TargetFramework net10.0-windows, UseWindowsForms true, PlatformTarget x64, and RuntimeIdentifier win-x64. Set App.Tests to net10.0-windows and x64. Remove generated Class1.cs, Form1.cs, and UnitTest1.cs files.

- [ ] **Step 4: Add repository exclusions**

~~~gitignore
bin/
obj/
artifacts/
.vs/
TestResults/
*.user
*.suo
~~~

- [ ] **Step 5: Verify and commit**

~~~powershell
dotnet restore RgbTelemetryController.sln
dotnet build RgbTelemetryController.sln -c Debug --no-restore
dotnet test RgbTelemetryController.sln -c Debug --no-build
git add .gitignore Directory.Build.props RgbTelemetryController.sln src tests
git commit -m "build: scaffold RGB telemetry controller"
~~~

Expected: zero build errors and a clean commit.

---

### Task 2: Implement deterministic piecewise color gradients

**Files:**
- Create: src/RgbTelemetryController.Core/Color/RgbColor.cs
- Create: src/RgbTelemetryController.Core/Color/PiecewiseGradient.cs
- Create: tests/RgbTelemetryController.Core.Tests/Color/PiecewiseGradientTests.cs

**Interfaces:**
- Consumes: finite numeric metric values.
- Produces: RgbColor, GradientStop, and PiecewiseGradient.Map(double).

- [ ] **Step 1: Write the failing tests**

~~~csharp
public sealed class PiecewiseGradientTests
{
    private static readonly PiecewiseGradient Temperature = new(
    [
        new(35, new(0, 0, 255)),
        new(50, new(0, 255, 0)),
        new(70, new(255, 255, 0)),
        new(85, new(255, 0, 0))
    ]);

    [Theory]
    [InlineData(20, 0, 0, 255)]
    [InlineData(35, 0, 0, 255)]
    [InlineData(50, 0, 255, 0)]
    [InlineData(85, 255, 0, 0)]
    [InlineData(100, 255, 0, 0)]
    public void Map_clamps_and_returns_stops(double value, byte r, byte g, byte b) =>
        Assert.Equal(new RgbColor(r, g, b), Temperature.Map(value));

    [Fact]
    public void Map_interpolates_between_stops() =>
        Assert.Equal(new RgbColor(128, 255, 0), Temperature.Map(60));
}
~~~

Also test empty stops, duplicate/decreasing values, and NaN; construction must throw ArgumentException.

- [ ] **Step 2: Run and confirm failure**

Run: dotnet test tests/RgbTelemetryController.Core.Tests --filter FullyQualifiedName~PiecewiseGradientTests

Expected: compiler errors for missing gradient types.

- [ ] **Step 3: Implement the minimal color types**

~~~csharp
public readonly record struct RgbColor(byte R, byte G, byte B)
{
    public static readonly RgbColor Black = new(0, 0, 0);
    public static readonly RgbColor DimPurple = new(64, 0, 64);

    public static RgbColor Lerp(RgbColor from, RgbColor to, double amount)
    {
        var t = Math.Clamp(amount, 0, 1);
        static byte Channel(byte a, byte b, double t) =>
            (byte)Math.Round(a + ((b - a) * t), MidpointRounding.AwayFromZero);
        return new(Channel(from.R, to.R, t), Channel(from.G, to.G, t), Channel(from.B, to.B, t));
    }
}

public readonly record struct GradientStop(double Value, RgbColor Color);
~~~

PiecewiseGradient validates at least two strictly increasing finite stops, clamps outside the range, and linearly interpolates inside it.

- [ ] **Step 4: Run and commit**

~~~powershell
dotnet test tests/RgbTelemetryController.Core.Tests --filter FullyQualifiedName~PiecewiseGradientTests
git add src/RgbTelemetryController.Core/Color tests/RgbTelemetryController.Core.Tests/Color
git commit -m "feat: add telemetry color gradients"
~~~

Expected: all gradient tests pass.

---

### Task 3: Implement smoothing, hold, and recovery

**Files:**
- Create: src/RgbTelemetryController.Core/Telemetry/MetricTracker.cs
- Create: src/RgbTelemetryController.Core/Telemetry/RawTelemetry.cs
- Create: tests/RgbTelemetryController.Core.Tests/Telemetry/MetricTrackerTests.cs

**Interfaces:**
- Consumes: raw nullable values and timestamps.
- Produces: MetricTracker.Update(double?, DateTimeOffset, bool) returning TrackedMetric.

- [ ] **Step 1: Write failing transition tests**

~~~csharp
[Fact]
public void Missing_value_is_held_then_marked_missing()
{
    var tracker = new MetricTracker(TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(10), 2);
    var t = DateTimeOffset.Parse("2026-08-01T12:00:00Z");
    tracker.Update(40, t, false);

    Assert.Equal(MetricStatus.Held, tracker.Update(null, t.AddSeconds(10), false).Status);
    Assert.Equal(MetricStatus.Missing, tracker.Update(null, t.AddSeconds(11), false).Status);
}

[Fact]
public void Recovery_requires_two_valid_samples()
{
    var tracker = new MetricTracker(TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(10), 2);
    var t = DateTimeOffset.Parse("2026-08-01T12:00:00Z");
    tracker.Update(null, t, false);
    tracker.Update(null, t.AddSeconds(11), false);

    Assert.Equal(MetricStatus.Missing, tracker.Update(50, t.AddSeconds(12), false).Status);
    Assert.Equal(MetricStatus.Valid, tracker.Update(50, t.AddSeconds(13), false).Status);
}

[Fact]
public void Critical_sample_bypasses_smoothing()
{
    var tracker = new MetricTracker(TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(10), 2);
    var t = DateTimeOffset.Parse("2026-08-01T12:00:00Z");
    tracker.Update(20, t, false);
    Assert.Equal(90, tracker.Update(90, t.AddSeconds(1), true).Value);
}
~~~

- [ ] **Step 2: Run and confirm failure**

Expected: missing MetricTracker, MetricStatus, and TrackedMetric.

- [ ] **Step 3: Implement contracts and tracker**

~~~csharp
public sealed record RawTelemetry(
    double? CpuPackageC,
    double? GpuCoreC,
    double? CpuLoadPercent,
    double? GpuLoadPercent);

public enum MetricStatus { Valid, Held, Missing }
public readonly record struct TrackedMetric(double? Value, MetricStatus Status);
~~~

MetricTracker rejects non-finite input, uses alpha = 1 - Math.Exp(-elapsed / timeConstant), holds the last value for 10 seconds, requires two valid samples after Missing, and immediately replaces the smoothed value when critical is true.

- [ ] **Step 4: Add EMA and invalid-value tests**

Test the exact formula for a one-second change from 20 to 80. Verify NaN and infinity take the missing path.

- [ ] **Step 5: Run and commit**

~~~powershell
dotnet test tests/RgbTelemetryController.Core.Tests --filter FullyQualifiedName~MetricTrackerTests
git add src/RgbTelemetryController.Core/Telemetry tests/RgbTelemetryController.Core.Tests/Telemetry
git commit -m "feat: track and smooth telemetry metrics"
~~~

---

### Task 4: Map telemetry and operating modes to lighting frames

**Files:**
- Create: src/RgbTelemetryController.Core/Color/DefaultGradients.cs
- Create: src/RgbTelemetryController.Core/Telemetry/TelemetryColorPolicy.cs
- Create: src/RgbTelemetryController.Core/Lighting/OperatingMode.cs
- Create: src/RgbTelemetryController.Core/Lighting/LightingFrame.cs
- Create: src/RgbTelemetryController.Core/Lighting/LightingPolicy.cs
- Create: tests/RgbTelemetryController.Core.Tests/Telemetry/TelemetryColorPolicyTests.cs
- Create: tests/RgbTelemetryController.Core.Tests/Lighting/LightingPolicyTests.cs

**Interfaces:**
- Consumes: four TrackedMetric values, mode, and motherboard-enabled flag.
- Produces: MetricColors and LightingFrame.

- [ ] **Step 1: Write failing telemetry-color tests**

~~~csharp
[Fact]
public void System_temperature_uses_hotter_cpu_or_gpu()
{
    var tracked = new TrackedTelemetry(
        new(55, MetricStatus.Valid), new(70, MetricStatus.Valid),
        new(10, MetricStatus.Valid), new(90, MetricStatus.Valid));

    var colors = TelemetryColorPolicy.CreateDefault().Map(tracked);

    Assert.Equal(new RgbColor(255, 255, 0), colors.SystemTemperature);
    Assert.Equal(new RgbColor(0, 255, 0), colors.CpuLoad);
    Assert.Equal(new RgbColor(255, 0, 0), colors.GpuLoad);
}

[Fact]
public void Missing_either_temperature_makes_system_zone_purple()
{
    var tracked = new TrackedTelemetry(
        new(null, MetricStatus.Missing), new(60, MetricStatus.Valid),
        new(20, MetricStatus.Valid), new(20, MetricStatus.Valid));
    Assert.Equal(RgbColor.DimPurple, TelemetryColorPolicy.CreateDefault().Map(tracked).SystemTemperature);
}
~~~

- [ ] **Step 2: Implement telemetry colors**

~~~csharp
public sealed record TrackedTelemetry(
    TrackedMetric CpuPackage,
    TrackedMetric GpuCore,
    TrackedMetric CpuLoad,
    TrackedMetric GpuLoad);

public sealed record MetricColors(
    RgbColor SystemTemperature,
    RgbColor CpuLoad,
    RgbColor GpuLoad);

public static class DefaultGradients
{
    public static IReadOnlyList<GradientStop> Temperature { get; } =
    [new(35, RgbColor.Blue), new(50, RgbColor.Green), new(70, RgbColor.Yellow), new(85, RgbColor.Red)];
    public static IReadOnlyList<GradientStop> Load { get; } =
    [new(10, RgbColor.Green), new(50, RgbColor.Yellow), new(90, RgbColor.Red)];
}
~~~

Add Red, Green, Blue, Yellow constants to RgbColor and use the approved gradients. Missing CPU or GPU temperature makes system temperature purple; a missing load affects only that load color.

- [ ] **Step 3: Write failing mode tests**

~~~csharp
[Theory]
[InlineData(OperatingMode.Dynamic, false)]
[InlineData(OperatingMode.InteriorOnly, true)]
public void Front_blackout_matches_mode(OperatingMode mode, bool black)
{
    var colors = new MetricColors(new(1, 2, 3), new(4, 5, 6), new(7, 8, 9));
    var frame = LightingPolicy.Build(mode, colors, true);
    Assert.Equal(black ? RgbColor.Black : colors.SystemTemperature, frame.Front);
}

[Fact]
public void All_off_blacks_every_zone()
{
    var colors = new MetricColors(new(1, 2, 3), new(4, 5, 6), new(7, 8, 9));
    Assert.All(LightingPolicy.Build(OperatingMode.AllOff, colors, true).AllColors,
        color => Assert.Equal(RgbColor.Black, color));
}
~~~

- [ ] **Step 4: Implement modes and frame**

~~~csharp
public enum OperatingMode { Dynamic, InteriorOnly, AllOff }

public sealed record LightingFrame(
    RgbColor Front,
    RgbColor WaterBlock,
    RgbColor Internal,
    RgbColor Gpu,
    RgbColor Motherboard)
{
    public IEnumerable<RgbColor> AllColors =>
        [Front, WaterBlock, Internal, Gpu, Motherboard];
}
~~~

Dynamic maps system temperature to Front/Internal/Motherboard, CPU load to WaterBlock, and GPU load to Gpu. InteriorOnly changes only Front to black. AllOff blacks all zones. A disabled motherboard is black in every mode.

- [ ] **Step 5: Run and commit**

~~~powershell
dotnet test tests/RgbTelemetryController.Core.Tests --filter "FullyQualifiedName~TelemetryColorPolicyTests|FullyQualifiedName~LightingPolicyTests"
git add src/RgbTelemetryController.Core tests/RgbTelemetryController.Core.Tests
git commit -m "feat: map telemetry and modes to lighting zones"
~~~

---

### Task 5: Persist validated configuration atomically

**Files:**
- Create: src/RgbTelemetryController.Core/Configuration/ControllerConfig.cs
- Create: src/RgbTelemetryController.App/Configuration/JsonConfigStore.cs
- Create: tests/RgbTelemetryController.App.Tests/Configuration/JsonConfigStoreTests.cs

**Interfaces:**
- Consumes: OperatingMode, gradients, and ARGB assignments.
- Produces: ControllerConfig.CreateDefault(), JsonConfigStore.LoadOrCreateAsync(), and SaveAsync().

- [ ] **Step 1: Write failing persistence tests**

~~~csharp
[Fact]
public async Task Round_trip_preserves_mapping_and_mode()
{
    using var temp = new TemporaryDirectory();
    var store = new JsonConfigStore(temp.Path, TimeProvider.System);
    var expected = ControllerConfig.CreateDefault() with
    {
        LastMode = OperatingMode.InteriorOnly,
        Channels = new(ArgbChannel.Strip2, ArgbChannel.Strip1, ArgbChannel.Strip3)
    };

    await store.SaveAsync(expected, CancellationToken.None);
    var actual = await store.LoadOrCreateAsync(CancellationToken.None);
    Assert.Equal(expected.LastMode, actual.LastMode);
    Assert.Equal(expected.Channels, actual.Channels);
    Assert.Equal(expected.TemperatureGradient, actual.TemperatureGradient);
    Assert.Equal(expected.LoadGradient, actual.LoadGradient);
}

[Fact]
public void Mapping_rejects_duplicate_strips() =>
    Assert.Throws<ArgumentException>(() =>
        new ChannelMapping(ArgbChannel.Strip1, ArgbChannel.Strip1, ArgbChannel.Strip3));
~~~

- [ ] **Step 2: Implement configuration models**

~~~csharp
public enum ArgbChannel { Strip1 = 1, Strip2 = 2, Strip3 = 3 }
public sealed record ChannelMapping
{
    public ArgbChannel Front { get; init; }
    public ArgbChannel WaterBlock { get; init; }
    public ArgbChannel Internal { get; init; }

    public ChannelMapping(ArgbChannel front, ArgbChannel waterBlock, ArgbChannel internalZone)
    {
        ArgbChannel[] values = [front, waterBlock, internalZone];
        if (values.Any(value => !Enum.IsDefined(value)) || values.Distinct().Count() != 3)
            throw new ArgumentException("ARGB channels must be valid and unique.");
        (Front, WaterBlock, Internal) = (front, waterBlock, internalZone);
    }
}

public sealed record ControllerConfig
{
    public int SchemaVersion { get; init; } = 1;
    public OperatingMode LastMode { get; init; } = OperatingMode.Dynamic;
    public ChannelMapping? Channels { get; init; }
    public bool MotherboardEnabled { get; init; } = true;
    public double SampleIntervalSeconds { get; init; } = 1;
    public double SmoothingTimeConstantSeconds { get; init; } = 1.5;
    public int SensorHoldSeconds { get; init; } = 10;
    public int RecoverySampleCount { get; init; } = 2;
    public IReadOnlyList<GradientStop> TemperatureGradient { get; init; } = DefaultGradients.Temperature;
    public IReadOnlyList<GradientStop> LoadGradient { get; init; } = DefaultGradients.Load;
    public static ControllerConfig CreateDefault() => new();
}
~~~

Validate ranges, unique channels, strict gradients, and schema version 1.

- [ ] **Step 3: Implement atomic storage**

Serialize to config.json.tmp in the same directory, flush and close, then call File.Move(temp, config, true). Missing configuration creates defaults. Malformed JSON moves to config.invalid-UTC.json. Missing SchemaVersion is version 0 and migrates by applying version-1 defaults. A future schema version is rejected and backed up.

- [ ] **Step 4: Add corruption and migration tests**

~~~csharp
[Fact]
public async Task Malformed_json_is_backed_up_and_replaced_with_defaults()
{
    using var temp = new TemporaryDirectory();
    await File.WriteAllTextAsync(Path.Combine(temp.Path, "config.json"), "{broken");
    var store = new JsonConfigStore(temp.Path, TimeProvider.System);

    var loaded = await store.LoadOrCreateAsync(CancellationToken.None);

    Assert.Equal(ControllerConfig.CreateDefault().LastMode, loaded.LastMode);
    Assert.Equal(ControllerConfig.CreateDefault().TemperatureGradient, loaded.TemperatureGradient);
    Assert.Equal(ControllerConfig.CreateDefault().LoadGradient, loaded.LoadGradient);
    Assert.Single(Directory.GetFiles(temp.Path, "config.invalid-*.json"));
}
~~~

Also assert version-0 migration, future-version rejection, and removal of the temporary file.
Define TemporaryDirectory as a private nested IDisposable test helper that creates a unique directory under Path.GetTempPath() and removes only that exact directory on disposal.

- [ ] **Step 5: Run and commit**

~~~powershell
dotnet test tests/RgbTelemetryController.App.Tests --filter FullyQualifiedName~JsonConfigStoreTests
git add src/RgbTelemetryController.Core/Configuration src/RgbTelemetryController.App/Configuration tests/RgbTelemetryController.App.Tests/Configuration
git commit -m "feat: persist controller configuration atomically"
~~~

---

### Task 6: Read CPU/GPU telemetry with NVML fallback

**Files:**
- Create: src/RgbTelemetryController.Core/Abstractions/IHardwareTelemetrySource.cs
- Create: src/RgbTelemetryController.App/Sensors/TelemetrySensorSelector.cs
- Create: src/RgbTelemetryController.App/Sensors/LibreHardwareTelemetrySource.cs
- Create: src/RgbTelemetryController.App/Sensors/NvmlClient.cs
- Create: tests/RgbTelemetryController.App.Tests/Sensors/TelemetrySensorSelectorTests.cs
- Create: tests/RgbTelemetryController.App.Tests/Sensors/LibreHardwareTelemetrySourceTests.cs

**Interfaces:**
- Consumes: LibreHardwareMonitor sensor inventory and optional NVML values.
- Produces: IHardwareTelemetrySource.ReadAsync() returning RawTelemetry.

- [ ] **Step 1: Define the boundary and failing selector test**

~~~csharp
public interface IHardwareTelemetrySource : IAsyncDisposable
{
    ValueTask<RawTelemetry> ReadAsync(CancellationToken cancellationToken);
}

public sealed record HardwareSensorReading(
    string HardwareType, string SensorType, string Name, double? Value);

[Fact]
public void Selects_cpu_package_total_load_and_gpu_core()
{
    HardwareSensorReading[] sensors =
    [
        new("Cpu", "Temperature", "Core Max", 62),
        new("Cpu", "Temperature", "CPU Package", 58),
        new("Cpu", "Load", "CPU Total", 40),
        new("GpuNvidia", "Temperature", "GPU Core", 55),
        new("GpuNvidia", "Load", "GPU Core", 75)
    ];

    Assert.Equal(new RawTelemetry(58, 55, 40, 75), TelemetrySensorSelector.Select(sensors));
}
~~~

Add tests for Core Max fallback and null GPU readings.

- [ ] **Step 2: Implement selector and LHM adapter**

Open one LibreHardwareMonitor.Hardware.Computer with CPU and GPU enabled. Recursively call Update() on hardware/sub-hardware, project sensors to HardwareSensorReading, then select in this exact order:

~~~text
CPU temperature: CPU Package, then Core Max
CPU load: CPU Total
GPU temperature: GpuNvidia + Temperature + GPU Core
GPU load: GpuNvidia + Load + GPU Core
~~~

Serialize access because the Computer object is not shared concurrently.

- [ ] **Step 3: Implement testable NVML fallback**

~~~csharp
public interface INvmlClient : IDisposable
{
    bool TryReadGpu0(out double temperatureC, out double utilizationPercent);
}

internal interface ILhmTelemetryReader : IDisposable
{
    RawTelemetry Read();
}
~~~

P/Invoke nvmlInit_v2, nvmlDeviceGetHandleByIndex_v2, nvmlDeviceGetTemperature, nvmlDeviceGetUtilizationRates, and nvmlShutdown from nvml.dll. Fill only null LHM GPU values. Missing NVML returns false and does not escape as an exception.

- [ ] **Step 4: Test fallback composition**

~~~csharp
[Fact]
public async Task Nvml_fills_only_missing_gpu_values()
{
    var lhm = new FakeLhmSnapshot(new RawTelemetry(60, null, 30, 70));
    var nvml = new FakeNvmlClient(55, 80);
    await using var source = new LibreHardwareTelemetrySource(lhm, nvml);

    Assert.Equal(new RawTelemetry(60, 55, 30, 70),
        await source.ReadAsync(CancellationToken.None));
}
~~~

FakeLhmSnapshot and FakeNvmlClient are private nested test doubles implementing ILhmTelemetryReader and INvmlClient. Add InternalsVisibleTo for App.Tests in the App project so tests can exercise the internal seam without making it a public API.

- [ ] **Step 5: Run and commit**

~~~powershell
dotnet test tests/RgbTelemetryController.App.Tests --filter "FullyQualifiedName~TelemetrySensorSelectorTests|FullyQualifiedName~LibreHardwareTelemetrySourceTests"
git add src/RgbTelemetryController.Core/Abstractions src/RgbTelemetryController.App/Sensors tests/RgbTelemetryController.App.Tests/Sensors
git commit -m "feat: read CPU and GPU telemetry"
~~~

---

### Task 7: Control Aura devices on a dedicated STA worker

**Files:**
- Create: src/RgbTelemetryController.Core/Abstractions/ILightingBackend.cs
- Create: src/RgbTelemetryController.App/Lighting/AuraStaWorker.cs
- Create: src/RgbTelemetryController.App/Lighting/AuraSdkFacade.cs
- Create: src/RgbTelemetryController.App/Lighting/AuraLightingBackend.cs
- Create: tests/RgbTelemetryController.App.Tests/Lighting/AuraLightingBackendTests.cs

**Interfaces:**
- Consumes: LightingFrame and ChannelMapping.
- Produces: acquire, enumerate, apply, identify, and release operations.

- [ ] **Step 1: Define the backend contract**

~~~csharp
public sealed record LightingDevice(string Name, int LightCount);

public interface ILightingBackend : IAsyncDisposable
{
    ValueTask AcquireAsync(CancellationToken cancellationToken);
    ValueTask<IReadOnlyList<LightingDevice>> EnumerateAsync(CancellationToken cancellationToken);
    ValueTask ApplyAsync(LightingFrame frame, ChannelMapping mapping, CancellationToken cancellationToken);
    ValueTask IdentifyAsync(CancellationToken cancellationToken);
    ValueTask ReleaseAsync(CancellationToken cancellationToken);
}
~~~

- [ ] **Step 2: Write failing mapping tests**

Use a fake facade with Vga 1, Mainboard_Master, and three AddressableStrip devices. With Front=Strip2, WaterBlock=Strip1, Internal=Strip3, assert exact device/colors. Assert Identify assigns Red/Green/Blue to Strip1/2/3 and calls Apply once per device.

~~~csharp
Assert.Equal(RgbColor.Red, fake.ColorOf("AddressableStrip 1"));
Assert.Equal(RgbColor.Green, fake.ColorOf("AddressableStrip 2"));
Assert.Equal(RgbColor.Blue, fake.ColorOf("AddressableStrip 3"));
~~~

Add Red, Green, and Blue constants to RgbColor.

- [ ] **Step 3: Implement AuraStaWorker**

Use a background Thread with ApartmentState.STA and BlockingCollection work items. Each delegate completes a TaskCompletionSource using RunContinuationsAsynchronously. Disposal releases Aura on that thread, completes the queue, joins it, and rejects new work.

- [ ] **Step 4: Implement dynamic COM facade**

On the STA thread:

~~~csharp
var type = Type.GetTypeFromProgID("aura.sdk.1", throwOnError: true)!;
dynamic sdk = Activator.CreateInstance(type)!;
sdk.SwitchMode();
dynamic devices = sdk.Enumerate(0u);
~~~

Read device Name and Lights.Count. Set every light's Red, Green, and Blue bytes, then call device.Apply(). Release with sdk.ReleaseControl(0u).

- [ ] **Step 5: Implement guards and mapping**

Require Vga 1, Mainboard_Master, and AddressableStrip 1/2/3. Never guess renamed/missing hardware. Throw AuraDeviceMismatchException for missing configured devices. Apply one solid color to every LED in each zone.

- [ ] **Step 6: Run and commit**

~~~powershell
dotnet test tests/RgbTelemetryController.App.Tests --filter FullyQualifiedName~AuraLightingBackendTests
git add src/RgbTelemetryController.Core/Abstractions/ILightingBackend.cs src/RgbTelemetryController.App/Lighting tests/RgbTelemetryController.App.Tests/Lighting
git commit -m "feat: control Aura lighting on an STA worker"
~~~

---

### Task 8: Orchestrate conflicts, telemetry state, and output

**Files:**
- Create: src/RgbTelemetryController.App/Runtime/ConflictDetector.cs
- Create: src/RgbTelemetryController.App/Runtime/ControllerLoop.cs
- Create: tests/RgbTelemetryController.App.Tests/Runtime/ConflictDetectorTests.cs
- Create: tests/RgbTelemetryController.App.Tests/Runtime/ControllerLoopTests.cs

**Interfaces:**
- Consumes: process snapshot, telemetry source, trackers, policies, backend, config, notifier, logger, and TimeProvider.
- Produces: RunIterationAsync(DateTimeOffset, CancellationToken) and RunAsync(CancellationToken).

- [ ] **Step 1: Write and implement read-only conflict detection**

~~~csharp
[Theory]
[InlineData("iCUE")]
[InlineData("Aura")]
[InlineData("ArmouryCrate")]
public void Known_rgb_process_is_a_conflict(string name)
{
    var detector = new ConflictDetector(new FakeProcessSnapshotSource(name));
    Assert.Equal(name, detector.GetConflict());
}
~~~

IProcessSnapshotSource exposes names only. Match case-insensitively. There is no termination method.

- [ ] **Step 2: Write failing controller transition tests**

~~~csharp
[Fact]
public async Task Conflict_releases_once_and_resumes_after_it_disappears()
{
    var fixture = ControllerFixture.Create();
    await fixture.Controller.RunIterationAsync(fixture.Now, CancellationToken.None);
    fixture.Processes.Set("iCUE");
    await fixture.Controller.RunIterationAsync(fixture.Now.AddSeconds(1), CancellationToken.None);
    await fixture.Controller.RunIterationAsync(fixture.Now.AddSeconds(2), CancellationToken.None);
    fixture.Processes.Set();

    await fixture.Controller.RunIterationAsync(fixture.Now.AddSeconds(3), CancellationToken.None);

    Assert.Equal(2, fixture.Lighting.AcquireCount);
    Assert.Equal(1, fixture.Lighting.ReleaseCount);
    Assert.Single(fixture.Notifications.Items);
}
~~~

Define ControllerFixture as a private nested sealed test fixture holding Controller, fake Processes, fake Lighting, fake Notifications, and a fixed Now; Create() wires only in-memory fakes and default configuration. Add tests for normal apply, telemetry exception survival, 11-second purple fallback, and two-sample recovery.

- [ ] **Step 3: Implement deterministic iteration**

RunIterationAsync checks conflicts first; it releases once and skips telemetry/output while suspended. Otherwise it acquires if needed, reads telemetry, updates trackers with critical thresholds 85/85/90/90, maps colors and mode, then applies the frame. Notification keys prevent repeats. Exceptions are sanitized and logged without ending future iterations.

- [ ] **Step 4: Implement timed loop**

Use PeriodicTimer with config.SampleIntervalSeconds. Run once immediately, then on ticks. Cancellation releases lighting in finally.

- [ ] **Step 5: Run and commit**

~~~powershell
dotnet test tests/RgbTelemetryController.App.Tests --filter "FullyQualifiedName~ConflictDetectorTests|FullyQualifiedName~ControllerLoopTests"
git add src/RgbTelemetryController.App/Runtime tests/RgbTelemetryController.App.Tests/Runtime
git commit -m "feat: orchestrate telemetry lighting runtime"
~~~

---

### Task 9: Build tray modes and channel identification

**Files:**
- Create: src/RgbTelemetryController.App/Tray/ChannelMappingValidator.cs
- Create: src/RgbTelemetryController.App/Tray/ChannelMappingDialog.cs
- Create: src/RgbTelemetryController.App/Tray/TrayApplicationContext.cs
- Create: tests/RgbTelemetryController.App.Tests/Tray/ChannelMappingValidatorTests.cs
- Create: tests/RgbTelemetryController.App.Tests/Tray/TrayCommandTests.cs

**Interfaces:**
- Consumes: controller commands, config store, backend, telemetry summary, notifier.
- Produces: exact tray menu and compact mapping dialog.

- [ ] **Step 1: Write and implement mapping validation**

~~~csharp
[Fact]
public void Three_unique_channels_are_valid() =>
    Assert.True(ChannelMappingValidator.TryCreate(1, 2, 3, out _, out _));

[Fact]
public void Duplicate_channels_are_rejected()
{
    Assert.False(ChannelMappingValidator.TryCreate(1, 1, 3, out _, out var error));
    Assert.Equal("Each physical zone must use a different ARGB strip.", error);
}
~~~

The dialog has fixed selectors Front, Water block, Internal zone, each listing Strip 1-3. Save validates and persists; Cancel changes nothing.

- [ ] **Step 2: Write tray command tests**

~~~csharp
[Theory]
[InlineData(OperatingMode.Dynamic)]
[InlineData(OperatingMode.InteriorOnly)]
[InlineData(OperatingMode.AllOff)]
public async Task Selecting_mode_persists_and_checks_it(OperatingMode mode)
{
    var fixture = TrayFixture.Create();
    await fixture.ClickModeAsync(mode);
    Assert.Equal(mode, fixture.Config.LastMode);
    Assert.True(fixture.IsChecked(mode));
}
~~~

Define TrayFixture as a private nested sealed fixture containing an in-memory config store, fake lighting backend, fake dialog factory, tray command model, and helpers ClickModeAsync/IsChecked. Keep command behavior outside direct ToolStrip click construction so these tests require no visible window. Also assert Identify calls IdentifyAsync, opens the dialog, restores the active mode after Save/Cancel, and persists mapping only on Save.

- [ ] **Step 3: Implement TrayApplicationContext**

Menu order:

~~~text
Dynamic
Interior only
All off
---
Identify ARGB channels
Open log
---
Exit
~~~

Tooltip contains bounded mode, CPU °C, GPU °C, CPU %, GPU %. Open log launches Explorer with the log selected. Exit cancels the loop, releases Aura, hides/disposes the icon, and exits.

- [ ] **Step 4: Implement first-run behavior**

When Channels is null, do not start dynamic output. Notify once and run Identify immediately. Save starts the selected mode; Cancel leaves lighting unconfigured and the app alive.

- [ ] **Step 5: Run and commit**

~~~powershell
dotnet test tests/RgbTelemetryController.App.Tests --filter "FullyQualifiedName~ChannelMappingValidatorTests|FullyQualifiedName~TrayCommandTests"
git add src/RgbTelemetryController.App/Tray tests/RgbTelemetryController.App.Tests/Tray
git commit -m "feat: add tray modes and channel identification"
~~~

---

### Task 10: Add single-instance, bounded logs, and install scripts

**Files:**
- Create: src/RgbTelemetryController.App/Runtime/SingleInstanceGuard.cs
- Create: src/RgbTelemetryController.App/Infrastructure/RollingFileLog.cs
- Create: scripts/install.ps1
- Create: scripts/uninstall.ps1
- Create: tests/RgbTelemetryController.App.Tests/Runtime/SingleInstanceGuardTests.cs
- Create: tests/RgbTelemetryController.App.Tests/Infrastructure/RollingFileLogTests.cs

**Interfaces:**
- Consumes: executable and local-app-data paths.
- Produces: one-instance guard, three-file 1 MiB rotation, logon Scheduled Task, safe uninstall.

- [ ] **Step 1: Write failing utility tests**

Acquire Local\RgbTelemetryController twice; the first succeeds and second fails. Write beyond 1,048,576 bytes; assert controller.log, .1, .2 exist and .3 does not. Log a user-profile path; assert it is stored with the prefix replaced by <profile>.

- [ ] **Step 2: Implement utilities**

Use a retained named Mutex. RollingFileLog serializes writes, rotates at 1,048,576 bytes, keeps three files total, timestamps in UTC, and redacts the current profile prefix.

- [ ] **Step 3: Implement install script**

~~~powershell
param([Parameter(Mandatory)][string]$PublishDirectory)
$ErrorActionPreference = 'Stop'
$installDir = Join-Path $env:LOCALAPPDATA 'Programs\RgbTelemetryController'
$taskName = 'RgbTelemetryController'
~~~

Verify the publish directory contains RgbTelemetryController.App.exe; copy it to installDir; create an at-logon task for the current interactive user with Highest run level; register only taskName; start it. Do not alter iCUE/AURA services or startup.

- [ ] **Step 4: Implement uninstall script**

Unregister only RgbTelemetryController, stop only RgbTelemetryController.App, remove the program directory, and preserve settings/logs unless -RemoveSettings is explicitly passed.

- [ ] **Step 5: Verify scripts/tests and commit**

~~~powershell
$null = [scriptblock]::Create((Get-Content -Raw scripts/install.ps1))
$null = [scriptblock]::Create((Get-Content -Raw scripts/uninstall.ps1))
dotnet test tests/RgbTelemetryController.App.Tests --filter "FullyQualifiedName~SingleInstanceGuardTests|FullyQualifiedName~RollingFileLogTests"
git add src/RgbTelemetryController.App/Runtime/SingleInstanceGuard.cs src/RgbTelemetryController.App/Infrastructure scripts tests/RgbTelemetryController.App.Tests
git commit -m "feat: add startup installation and runtime safeguards"
~~~

---

### Task 11: Compose, document, publish, install, and verify

**Files:**
- Create: src/RgbTelemetryController.App/Program.cs
- Create: src/RgbTelemetryController.App/AppHost.cs
- Create: README.md
- Modify: src/RgbTelemetryController.App/RgbTelemetryController.App.csproj

**Interfaces:**
- Consumes: every Core policy and App adapter.
- Produces: self-contained executable and recorded acceptance evidence.

- [ ] **Step 1: Write composition smoke test**

~~~csharp
[Fact]
public async Task Test_composition_runs_one_iteration_without_external_boundaries()
{
    var dependencies = TestDependencies.AllFake();
    await using var host = AppHost.CreateForTesting(dependencies);
    await host.Controller.RunIterationAsync(DateTimeOffset.Parse("2026-08-01T12:00:00Z"), CancellationToken.None);
    Assert.Equal(1, dependencies.Lighting.ApplyCount);
}
~~~

Define TestDependencies as a private nested test record whose AllFake() factory supplies an in-memory config store, fixed telemetry source, fake lighting backend, empty process snapshot, collecting notifier/logger, and fixed TimeProvider. Assert those fakes recorded no COM, NVML, filesystem, or real process-table access.

- [ ] **Step 2: Implement AppHost and Program**

AppHost.CreateProduction builds local paths, loads config, creates logger, LHM/NVML source, Aura STA backend, conflict detector, controller loop, and tray. Program owns the single-instance mutex. AppHost implements IAsyncDisposable; disposal cancels the loop, releases Aura, closes sensors, and disposes the STA worker.

~~~csharp
[STAThread]
internal static class Program
{
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        using var instance = SingleInstanceGuard.TryAcquire("Local\\RgbTelemetryController");
        if (instance is null) return;
        var host = AppHost.CreateProduction();
        try
        {
            Application.Run(host.TrayContext);
        }
        finally
        {
            host.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }
}
~~~

Keep shutdown idempotent so Exit and the Program finally block can both request it safely. Bridge asynchronous disposal only after the WinForms message loop exits; async void is allowed only for WinForms event handlers.

- [ ] **Step 3: Write README**

Document SDK prerequisite, build/test/publish, install/uninstall, all three modes, red/green/blue first-run mapping, conflict behavior, config/log locations, remapping after cable moves, and explicit settings removal.

- [ ] **Step 4: Run full automated verification**

~~~powershell
dotnet restore RgbTelemetryController.sln
dotnet build RgbTelemetryController.sln -c Release --no-restore
dotnet test RgbTelemetryController.sln -c Release --no-build --logger "console;verbosity=normal"
dotnet publish src/RgbTelemetryController.App/RgbTelemetryController.App.csproj -c Release -r win-x64 --self-contained true -o artifacts/publish
~~~

Expected: zero warnings, all tests pass, publish contains RgbTelemetryController.App.exe.

- [ ] **Step 5: Install and complete physical mapping**

Run elevated:

~~~powershell
.\scripts\install.ps1 -PublishDirectory .\artifacts\publish
~~~

Choose Identify ARGB channels. Record which physical zones are red, green, and blue, save Front/Water block/Internal mapping, and restore the selected mode. This checkpoint requires the user to see the case.

- [ ] **Step 6: Record ten hardware checks**

1. GPU, motherboard, and three strips enumerate.
2. Red/green/blue mapping is unambiguous.
3. CPU load independently changes water-block color.
4. GPU load independently changes GPU color.
5. Front/internal follow max(CPU Package, GPU Core).
6. Interior only blacks only front.
7. All off blacks every Aura device.
8. Last mode survives sign-out/sign-in.
9. iCUE/AURA suspends output without termination.
10. Sensor loss holds 10 seconds, becomes purple, then recovers after two valid samples.

Do not report an unobserved hardware check as passed.

- [ ] **Step 7: Review and commit**

~~~powershell
git status --short
git diff --check
git diff --stat
git add README.md src tests scripts .gitignore Directory.Build.props RgbTelemetryController.sln
git commit -m "feat: deliver RGB telemetry controller"
git status --short
~~~

Expected: clean status and only planned implementation files.

## Final Completion Gate

Before reporting completion, invoke superpowers:verification-before-completion. Rerun Release build, tests, and publish; review Git status and recent commits; report every hardware check as passed or explicitly incomplete. Do not install the SDK, create the Scheduled Task, stop processes, or change lighting until the user chooses an execution option and the matching execution skill is active.
