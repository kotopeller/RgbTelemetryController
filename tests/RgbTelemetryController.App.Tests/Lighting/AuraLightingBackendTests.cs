using System.Collections.Concurrent;
using RgbTelemetryController.App.Lighting;
using RgbTelemetryController.Core.Abstractions;
using RgbTelemetryController.Core.Color;
using RgbTelemetryController.Core.Configuration;
using RgbTelemetryController.Core.Lighting;

namespace RgbTelemetryController.App.Tests.Lighting;

public sealed class AuraLightingBackendTests
{
    private static readonly LightingDevice[] ExpectedDevices =
    [
        new("Vga 1", 4),
        new("Mainboard_Master", 4),
        new("AddressableStrip 1", 120),
        new("AddressableStrip 2", 120),
        new("AddressableStrip 3", 120)
    ];

    [Fact]
    public async Task Apply_maps_each_frame_zone_to_the_configured_device()
    {
        var fake = new FakeAuraSdkFacade(ExpectedDevices);
        await using var backend = new AuraLightingBackend(() => fake);
        var frame = new LightingFrame(
            new RgbColor(1, 2, 3),
            new RgbColor(4, 5, 6),
            new RgbColor(7, 8, 9),
            new RgbColor(10, 11, 12),
            new RgbColor(13, 14, 15));
        var mapping = new ChannelMapping(
            ArgbChannel.Strip2,
            ArgbChannel.Strip1,
            ArgbChannel.Strip3);

        await backend.AcquireAsync(CancellationToken.None);
        await backend.EnumerateAsync(CancellationToken.None);
        await backend.ApplyAsync(frame, mapping, CancellationToken.None);

        Assert.Equal(new RgbColor(10, 11, 12), fake.SingleColorOf("Vga 1"));
        Assert.Equal(new RgbColor(13, 14, 15), fake.SingleColorOf("Mainboard_Master"));
        Assert.Equal(new RgbColor(4, 5, 6), fake.SingleColorOf("AddressableStrip 1"));
        Assert.Equal(new RgbColor(1, 2, 3), fake.SingleColorOf("AddressableStrip 2"));
        Assert.Equal(new RgbColor(7, 8, 9), fake.SingleColorOf("AddressableStrip 3"));
        Assert.Equal(5, fake.Applications.Count);
    }

    [Fact]
    public async Task Identify_assigns_fixed_colors_to_the_three_argb_channels()
    {
        var fake = new FakeAuraSdkFacade(ExpectedDevices);
        await using var backend = new AuraLightingBackend(() => fake);

        await backend.AcquireAsync(CancellationToken.None);
        await backend.EnumerateAsync(CancellationToken.None);
        await backend.IdentifyAsync(CancellationToken.None);

        Assert.Equal(RgbColor.Red, fake.SingleColorOf("AddressableStrip 1"));
        Assert.Equal(RgbColor.Green, fake.SingleColorOf("AddressableStrip 2"));
        Assert.Equal(RgbColor.Blue, fake.SingleColorOf("AddressableStrip 3"));
        Assert.Equal(3, fake.Applications.Count);
    }

    [Fact]
    public async Task Enumerate_rejects_a_renamed_required_device_instead_of_guessing()
    {
        var fake = new FakeAuraSdkFacade(
        [
            .. ExpectedDevices[..^1],
            new LightingDevice("AddressableStrip Renamed", 120)
        ]);
        await using var backend = new AuraLightingBackend(() => fake);

        await backend.AcquireAsync(CancellationToken.None);
        var exception = await Assert.ThrowsAsync<AuraDeviceMismatchException>(
            () => backend.EnumerateAsync(CancellationToken.None).AsTask());

        Assert.Equal(["AddressableStrip 3"], exception.DeviceNames);
    }

    [Fact]
    public async Task Enumerate_rejects_a_required_device_without_usable_lights()
    {
        var fake = new FakeAuraSdkFacade(
            ExpectedDevices.Select(device => device.Name == "Vga 1" ? device with { LightCount = 0 } : device));
        await using var backend = new AuraLightingBackend(() => fake);

        await backend.AcquireAsync(CancellationToken.None);
        var exception = await Assert.ThrowsAsync<AuraDeviceMismatchException>(
            () => backend.EnumerateAsync(CancellationToken.None).AsTask());

        Assert.Equal(["Vga 1"], exception.DeviceNames);
    }

    [Fact]
    public async Task Facade_lifecycle_and_lighting_calls_stay_on_one_sta_thread()
    {
        var fake = new FakeAuraSdkFacade(ExpectedDevices);
        var backend = new AuraLightingBackend(() => fake);
        var frame = new LightingFrame(RgbColor.Red, RgbColor.Green, RgbColor.Blue, RgbColor.Yellow, RgbColor.Black);
        var mapping = new ChannelMapping(ArgbChannel.Strip1, ArgbChannel.Strip2, ArgbChannel.Strip3);

        await backend.AcquireAsync(CancellationToken.None);
        await backend.EnumerateAsync(CancellationToken.None);
        await backend.ApplyAsync(frame, mapping, CancellationToken.None);
        await backend.ReleaseAsync(CancellationToken.None);
        await backend.DisposeAsync();

        Assert.NotEmpty(fake.ThreadObservations);
        Assert.Single(fake.ThreadObservations.Select(observation => observation.ThreadId).Distinct());
        Assert.All(fake.ThreadObservations, observation => Assert.Equal(ApartmentState.STA, observation.ApartmentState));
    }

    [Fact]
    public async Task Acquire_release_and_dispose_are_idempotent()
    {
        var fake = new FakeAuraSdkFacade(ExpectedDevices);
        var backend = new AuraLightingBackend(() => fake);

        await backend.AcquireAsync(CancellationToken.None);
        await backend.AcquireAsync(CancellationToken.None);
        await backend.ReleaseAsync(CancellationToken.None);
        await backend.ReleaseAsync(CancellationToken.None);
        await backend.DisposeAsync();
        await backend.DisposeAsync();

        Assert.Equal(1, fake.AcquireCount);
        Assert.Equal(1, fake.ReleaseCount);
        Assert.Equal(1, fake.DisposeCount);
    }

    [Fact]
    public async Task Dispose_releases_an_acquired_facade_before_disposing_it()
    {
        var fake = new FakeAuraSdkFacade(ExpectedDevices);
        var backend = new AuraLightingBackend(() => fake);

        await backend.AcquireAsync(CancellationToken.None);
        await backend.DisposeAsync();

        Assert.Equal(["Acquire", "Release", "Dispose"], fake.Lifecycle);
    }

    [Fact]
    public async Task Worker_runs_work_on_its_sta_thread_and_rejects_work_after_disposal()
    {
        var callerThreadId = Environment.CurrentManagedThreadId;
        var worker = new AuraStaWorker();

        var observation = await worker.InvokeAsync(
            () => (Environment.CurrentManagedThreadId, Thread.CurrentThread.GetApartmentState()),
            CancellationToken.None);
        await worker.DisposeAsync();

        Assert.NotEqual(callerThreadId, observation.CurrentManagedThreadId);
        Assert.Equal(ApartmentState.STA, observation.Item2);
        await Assert.ThrowsAsync<ObjectDisposedException>(
            () => worker.InvokeAsync(() => 42, CancellationToken.None).AsTask());
        await worker.DisposeAsync();
    }

    private sealed class FakeAuraSdkFacade(IEnumerable<LightingDevice> devices) : IAuraSdkFacade
    {
        private readonly IReadOnlyList<LightingDevice> _devices = devices.ToArray();

        public ConcurrentQueue<(string DeviceName, RgbColor Color)> Applications { get; } = new();

        public ConcurrentQueue<(int ThreadId, ApartmentState ApartmentState)> ThreadObservations { get; } = new();

        public List<string> Lifecycle { get; } = [];

        public int AcquireCount { get; private set; }

        public int ReleaseCount { get; private set; }

        public int DisposeCount { get; private set; }

        public void Acquire()
        {
            ObserveThread();
            AcquireCount++;
            Lifecycle.Add("Acquire");
        }

        public IReadOnlyList<LightingDevice> Enumerate()
        {
            ObserveThread();
            return _devices;
        }

        public void Apply(string deviceName, RgbColor color)
        {
            ObserveThread();
            Applications.Enqueue((deviceName, color));
        }

        public void Release()
        {
            ObserveThread();
            ReleaseCount++;
            Lifecycle.Add("Release");
        }

        public void Dispose()
        {
            ObserveThread();
            DisposeCount++;
            Lifecycle.Add("Dispose");
        }

        public RgbColor SingleColorOf(string deviceName) =>
            Assert.Single(Applications, application => application.DeviceName == deviceName).Color;

        private void ObserveThread() => ThreadObservations.Enqueue(
            (Environment.CurrentManagedThreadId, Thread.CurrentThread.GetApartmentState()));
    }
}
