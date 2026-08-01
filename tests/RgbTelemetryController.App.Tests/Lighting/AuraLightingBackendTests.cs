using System.Collections.Concurrent;
using RgbTelemetryController.App.Lighting;
using RgbTelemetryController.Core.Abstractions;
using RgbTelemetryController.Core.Color;
using RgbTelemetryController.Core.Configuration;
using RgbTelemetryController.Core.Lighting;

namespace RgbTelemetryController.App.Tests.Lighting;

public sealed class AuraLightingBackendTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);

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
        var backend = new AuraLightingBackend(() => fake);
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

        try
        {
            await backend.AcquireAsync(CancellationToken.None).AsTask().WaitAsync(TestTimeout);
            await backend.EnumerateAsync(CancellationToken.None).AsTask().WaitAsync(TestTimeout);
            await backend.ApplyAsync(frame, mapping, CancellationToken.None).AsTask().WaitAsync(TestTimeout);

            Assert.Equal(new RgbColor(10, 11, 12), fake.SingleColorOf("Vga 1"));
            Assert.Equal(new RgbColor(13, 14, 15), fake.SingleColorOf("Mainboard_Master"));
            Assert.Equal(new RgbColor(4, 5, 6), fake.SingleColorOf("AddressableStrip 1"));
            Assert.Equal(new RgbColor(1, 2, 3), fake.SingleColorOf("AddressableStrip 2"));
            Assert.Equal(new RgbColor(7, 8, 9), fake.SingleColorOf("AddressableStrip 3"));
            Assert.Equal(5, fake.Applications.Count);
        }
        finally
        {
            await backend.DisposeAsync().AsTask().WaitAsync(TestTimeout);
        }
    }

    [Fact]
    public async Task Identify_assigns_fixed_colors_to_the_three_argb_channels()
    {
        var fake = new FakeAuraSdkFacade(ExpectedDevices);
        var backend = new AuraLightingBackend(() => fake);

        try
        {
            await backend.AcquireAsync(CancellationToken.None).AsTask().WaitAsync(TestTimeout);
            await backend.EnumerateAsync(CancellationToken.None).AsTask().WaitAsync(TestTimeout);
            await backend.IdentifyAsync(CancellationToken.None).AsTask().WaitAsync(TestTimeout);

            Assert.Equal(RgbColor.Red, fake.SingleColorOf("AddressableStrip 1"));
            Assert.Equal(RgbColor.Green, fake.SingleColorOf("AddressableStrip 2"));
            Assert.Equal(RgbColor.Blue, fake.SingleColorOf("AddressableStrip 3"));
            Assert.Equal(3, fake.Applications.Count);
        }
        finally
        {
            await backend.DisposeAsync().AsTask().WaitAsync(TestTimeout);
        }
    }

    [Fact]
    public async Task Blackout_sets_every_enumerated_Aura_device_to_black_without_a_channel_mapping()
    {
        var devices = ExpectedDevices.Append(new LightingDevice("Additional Aura Device", 8)).ToArray();
        var fake = new FakeAuraSdkFacade(devices);
        var backend = new AuraLightingBackend(() => fake);

        try
        {
            await backend.AcquireAsync(CancellationToken.None).AsTask().WaitAsync(TestTimeout);

            await backend.BlackoutAsync(CancellationToken.None).AsTask().WaitAsync(TestTimeout);

            Assert.Equal(devices.Length, fake.Applications.Count);
            Assert.Equal(
                devices.Select(device => device.Name).Order(StringComparer.Ordinal),
                fake.Applications.Select(application => application.DeviceName).Order(StringComparer.Ordinal));
            Assert.All(fake.Applications, application => Assert.Equal(RgbColor.Black, application.Color));
        }
        finally
        {
            await backend.DisposeAsync().AsTask().WaitAsync(TestTimeout);
        }
    }

    [Fact]
    public async Task Concrete_facade_blackout_reaches_every_duplicate_named_device_instance()
    {
        var worker = new AuraStaWorker();
        var first = new FakeComDevice("Duplicate Aura Device", 2);
        var second = new FakeComDevice("Duplicate Aura Device", 3);
        foreach (var light in first.Lights.Items.Concat(second.Lights.Items))
        {
            light.Red = 10;
            light.Green = 20;
            light.Blue = 30;
        }

        var collection = new FakeComDeviceCollection([first, second]);
        var releaseAttempts = new List<object>();
        var facade = new AuraSdkFacade(
            () => new FakeComSdk(collection),
            releaseAttempts.Add);

        try
        {
            await worker.InvokeAsync(facade.Acquire, CancellationToken.None).AsTask().WaitAsync(TestTimeout);
            _ = await worker.InvokeAsync(facade.Enumerate, CancellationToken.None)
                .AsTask().WaitAsync(TestTimeout);

            Assert.Equal([0, 1], collection.RequestedIndices);
            Assert.DoesNotContain(collection.Count, collection.RequestedIndices);
            Assert.DoesNotContain(first, releaseAttempts);
            Assert.DoesNotContain(second, releaseAttempts);
            first.Lights.RequestedIndices.Clear();
            second.Lights.RequestedIndices.Clear();

            await worker.InvokeAsync(
                () => facade.ApplyAll(RgbColor.Black),
                CancellationToken.None).AsTask().WaitAsync(TestTimeout);

            Assert.Equal([0, 1], first.Lights.RequestedIndices);
            Assert.Equal([0, 1, 2], second.Lights.RequestedIndices);
            Assert.DoesNotContain(first.Lights.Count, first.Lights.RequestedIndices);
            Assert.DoesNotContain(second.Lights.Count, second.Lights.RequestedIndices);
            Assert.Equal(1, first.ApplyCount);
            Assert.Equal(1, second.ApplyCount);
            Assert.All(
                first.Lights.Items.Concat(second.Lights.Items),
                light => Assert.Equal(RgbColor.Black, new RgbColor(light.Red, light.Green, light.Blue)));
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => worker.InvokeAsync(
                    () => facade.Apply("Duplicate Aura Device", RgbColor.Red),
                    CancellationToken.None).AsTask()).WaitAsync(TestTimeout);

            await worker.InvokeAsync(facade.Release, CancellationToken.None).AsTask().WaitAsync(TestTimeout);
            Assert.Contains(first, releaseAttempts);
            Assert.Contains(second, releaseAttempts);
        }
        finally
        {
            await worker.InvokeAsync(facade.Dispose, CancellationToken.None).AsTask().WaitAsync(TestTimeout);
            await worker.DisposeAsync().AsTask().WaitAsync(TestTimeout);
        }
    }

    [Fact]
    public async Task Enumerate_rejects_a_renamed_required_device_instead_of_guessing()
    {
        var fake = new FakeAuraSdkFacade(
        [
            .. ExpectedDevices[..^1],
            new LightingDevice("AddressableStrip Renamed", 120)
        ]);
        var backend = new AuraLightingBackend(() => fake);

        try
        {
            await backend.AcquireAsync(CancellationToken.None).AsTask().WaitAsync(TestTimeout);
            var exception = await Assert.ThrowsAsync<AuraDeviceMismatchException>(
                () => backend.EnumerateAsync(CancellationToken.None).AsTask()).WaitAsync(TestTimeout);

            Assert.Equal(["AddressableStrip 3"], exception.DeviceNames);
            Assert.Equal(ExpectedDevices.Select(device => device.Name), exception.AllowedDeviceNames);
            Assert.Equal(
                fake.Devices.Select(device => device.Name),
                exception.CurrentDeviceNames);
        }
        finally
        {
            await backend.DisposeAsync().AsTask().WaitAsync(TestTimeout);
        }
    }

    [Fact]
    public async Task Enumerate_rejects_a_required_device_without_usable_lights()
    {
        var fake = new FakeAuraSdkFacade(
            ExpectedDevices.Select(device => device.Name == "Vga 1" ? device with { LightCount = 0 } : device));
        var backend = new AuraLightingBackend(() => fake);

        try
        {
            await backend.AcquireAsync(CancellationToken.None).AsTask().WaitAsync(TestTimeout);
            var exception = await Assert.ThrowsAsync<AuraDeviceMismatchException>(
                () => backend.EnumerateAsync(CancellationToken.None).AsTask()).WaitAsync(TestTimeout);

            Assert.Equal(["Vga 1"], exception.DeviceNames);
        }
        finally
        {
            await backend.DisposeAsync().AsTask().WaitAsync(TestTimeout);
        }
    }

    [Fact]
    public async Task Concrete_facade_enumerates_zero_based_devices_and_includes_index_zero()
    {
        var worker = new AuraStaWorker();
        var devices = ExpectedDevices
            .Select(device => new FakeComDevice(device.Name, device.LightCount))
            .ToArray();
        var collection = new FakeComDeviceCollection(devices);
        var facade = new AuraSdkFacade(() => new FakeComSdk(collection), static _ => { });

        try
        {
            await worker.InvokeAsync(facade.Acquire, CancellationToken.None).AsTask().WaitAsync(TestTimeout);

            var enumerated = await worker.InvokeAsync(facade.Enumerate, CancellationToken.None)
                .AsTask().WaitAsync(TestTimeout);

            Assert.Equal(ExpectedDevices, enumerated);
            Assert.Equal([0, 1, 2, 3, 4], collection.RequestedIndices);
            Assert.DoesNotContain(collection.Count, collection.RequestedIndices);
            Assert.All(devices, device => Assert.Equal([0], device.Lights.RequestedIndices));
        }
        finally
        {
            await worker.InvokeAsync(facade.Dispose, CancellationToken.None).AsTask().WaitAsync(TestTimeout);
            await worker.DisposeAsync().AsTask().WaitAsync(TestTimeout);
        }
    }

    [Fact]
    public async Task Concrete_facade_applies_color_to_every_zero_based_light_without_requesting_count()
    {
        var worker = new AuraStaWorker();
        var device = new FakeComDevice("Vga 1", 4);
        var facade = new AuraSdkFacade(
            () => new FakeComSdk(new FakeComDeviceCollection([device])),
            static _ => { });
        var expected = new RgbColor(17, 34, 51);

        try
        {
            await worker.InvokeAsync(facade.Acquire, CancellationToken.None).AsTask().WaitAsync(TestTimeout);
            _ = await worker.InvokeAsync(facade.Enumerate, CancellationToken.None).AsTask().WaitAsync(TestTimeout);
            device.Lights.RequestedIndices.Clear();

            await worker.InvokeAsync(
                () => facade.Apply(device.Name, expected),
                CancellationToken.None).AsTask().WaitAsync(TestTimeout);

            Assert.Equal([0, 1, 2, 3], device.Lights.RequestedIndices);
            Assert.DoesNotContain(device.Lights.Count, device.Lights.RequestedIndices);
            Assert.All(
                device.Lights.Items,
                light => Assert.Equal(expected, new RgbColor(light.Red, light.Green, light.Blue)));
            Assert.Equal(1, device.ApplyCount);
        }
        finally
        {
            await worker.InvokeAsync(facade.Dispose, CancellationToken.None).AsTask().WaitAsync(TestTimeout);
            await worker.DisposeAsync().AsTask().WaitAsync(TestTimeout);
        }
    }

    [Fact]
    public async Task Facade_probe_releases_lights_even_when_first_light_release_fails()
    {
        var worker = new AuraStaWorker();
        var device = new FakeComDevice("Vga 1", 1);
        var collection = new FakeComDeviceCollection([device]);
        var sdk = new FakeComSdk(collection);
        var releaseAttempts = new List<object>();
        var facade = new AuraSdkFacade(
            () => sdk,
            value =>
            {
                releaseAttempts.Add(value);
                if (ReferenceEquals(value, device.Lights.Items[0]))
                {
                    throw new InvalidOperationException("first light release failed");
                }
            });

        try
        {
            await worker.InvokeAsync(facade.Acquire, CancellationToken.None).AsTask().WaitAsync(TestTimeout);

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => worker.InvokeAsync(facade.Enumerate, CancellationToken.None).AsTask()).WaitAsync(TestTimeout);

            Assert.Equal("first light release failed", exception.Message);
            Assert.Contains(device.Lights.Items[0], releaseAttempts);
            Assert.Contains(device.Lights, releaseAttempts);
        }
        finally
        {
            await worker.InvokeAsync(facade.Dispose, CancellationToken.None).AsTask().WaitAsync(TestTimeout);
            await worker.DisposeAsync().AsTask().WaitAsync(TestTimeout);
        }
    }

    [Fact]
    public async Task Facade_lifecycle_and_lighting_calls_stay_on_one_sta_thread()
    {
        var fake = new FakeAuraSdkFacade(ExpectedDevices);
        var backend = new AuraLightingBackend(() => fake);
        var frame = new LightingFrame(RgbColor.Red, RgbColor.Green, RgbColor.Blue, RgbColor.Yellow, RgbColor.Black);
        var mapping = new ChannelMapping(ArgbChannel.Strip1, ArgbChannel.Strip2, ArgbChannel.Strip3);

        await backend.AcquireAsync(CancellationToken.None).AsTask().WaitAsync(TestTimeout);
        await backend.EnumerateAsync(CancellationToken.None).AsTask().WaitAsync(TestTimeout);
        await backend.ApplyAsync(frame, mapping, CancellationToken.None).AsTask().WaitAsync(TestTimeout);
        await backend.ReleaseAsync(CancellationToken.None).AsTask().WaitAsync(TestTimeout);
        await backend.DisposeAsync().AsTask().WaitAsync(TestTimeout);

        Assert.NotEmpty(fake.ThreadObservations);
        Assert.Single(fake.ThreadObservations.Select(observation => observation.ThreadId).Distinct());
        Assert.All(fake.ThreadObservations, observation => Assert.Equal(ApartmentState.STA, observation.ApartmentState));
    }

    [Fact]
    public async Task Acquire_release_and_dispose_are_idempotent()
    {
        var fake = new FakeAuraSdkFacade(ExpectedDevices);
        var backend = new AuraLightingBackend(() => fake);

        await backend.AcquireAsync(CancellationToken.None).AsTask().WaitAsync(TestTimeout);
        await backend.AcquireAsync(CancellationToken.None).AsTask().WaitAsync(TestTimeout);
        await backend.ReleaseAsync(CancellationToken.None).AsTask().WaitAsync(TestTimeout);
        await backend.ReleaseAsync(CancellationToken.None).AsTask().WaitAsync(TestTimeout);
        await backend.DisposeAsync().AsTask().WaitAsync(TestTimeout);
        await backend.DisposeAsync().AsTask().WaitAsync(TestTimeout);

        Assert.Equal(1, fake.AcquireCount);
        Assert.Equal(1, fake.ReleaseCount);
        Assert.Equal(1, fake.DisposeCount);
    }

    [Fact]
    public async Task Dispose_releases_an_acquired_facade_before_disposing_it()
    {
        var fake = new FakeAuraSdkFacade(ExpectedDevices);
        var backend = new AuraLightingBackend(() => fake);

        await backend.AcquireAsync(CancellationToken.None).AsTask().WaitAsync(TestTimeout);
        await backend.DisposeAsync().AsTask().WaitAsync(TestTimeout);

        Assert.Equal(["Acquire", "Release", "Dispose"], fake.Lifecycle);
    }

    [Fact]
    public async Task Worker_runs_work_on_its_sta_thread_and_rejects_work_after_disposal()
    {
        var callerThreadId = Environment.CurrentManagedThreadId;
        var worker = new AuraStaWorker();

        var observation = await worker.InvokeAsync(
            () => (Environment.CurrentManagedThreadId, Thread.CurrentThread.GetApartmentState()),
            CancellationToken.None).AsTask().WaitAsync(TestTimeout);
        await worker.DisposeAsync().AsTask().WaitAsync(TestTimeout);

        Assert.NotEqual(callerThreadId, observation.CurrentManagedThreadId);
        Assert.Equal(ApartmentState.STA, observation.Item2);
        await Assert.ThrowsAsync<ObjectDisposedException>(
            () => worker.InvokeAsync(() => 42, CancellationToken.None).AsTask()).WaitAsync(TestTimeout);
        await worker.DisposeAsync().AsTask().WaitAsync(TestTimeout);
    }

    [Fact]
    public async Task Worker_terminal_cleanup_drains_accepted_work_and_closes_admission_atomically()
    {
        var worker = new AuraStaWorker();
        using var workStarted = new ManualResetEventSlim();
        using var releaseWork = new ManualResetEventSlim();
        var order = new ConcurrentQueue<string>();

        try
        {
            var first = worker.InvokeAsync(
                () =>
                {
                    order.Enqueue("first-started");
                    workStarted.Set();
                    WaitOrThrow(releaseWork, nameof(releaseWork));
                    order.Enqueue("first-finished");
                },
                CancellationToken.None).AsTask();
            Assert.True(workStarted.Wait(TestTimeout));
            var second = worker.InvokeAsync(() => order.Enqueue("second"), CancellationToken.None).AsTask();

            var stopped = worker.StopAsync(() => order.Enqueue("cleanup")).AsTask();
            var rejected = worker.InvokeAsync(() => order.Enqueue("late"), CancellationToken.None).AsTask();
            releaseWork.Set();

            await first.WaitAsync(TestTimeout);
            await second.WaitAsync(TestTimeout);
            await stopped.WaitAsync(TestTimeout);
            await Assert.ThrowsAsync<ObjectDisposedException>(() => rejected).WaitAsync(TestTimeout);
            await worker.StopAsync(() => order.Enqueue("duplicate-cleanup")).AsTask().WaitAsync(TestTimeout);
            Assert.Equal(["first-started", "first-finished", "second", "cleanup"], order);
        }
        finally
        {
            releaseWork.Set();
            await worker.DisposeAsync().AsTask().WaitAsync(TestTimeout);
        }
    }

    [Fact]
    public async Task Worker_cancels_queued_work_without_running_it_and_still_stops()
    {
        var worker = new AuraStaWorker();
        using var workStarted = new ManualResetEventSlim();
        using var releaseWork = new ManualResetEventSlim();
        using var cancellation = new CancellationTokenSource();
        var queuedWorkRan = false;

        try
        {
            var first = worker.InvokeAsync(
                () =>
                {
                    workStarted.Set();
                    WaitOrThrow(releaseWork, nameof(releaseWork));
                },
                CancellationToken.None).AsTask();
            Assert.True(workStarted.Wait(TestTimeout));
            var canceled = worker.InvokeAsync(() => queuedWorkRan = true, cancellation.Token).AsTask();
            cancellation.Cancel();
            var stopped = worker.DisposeAsync().AsTask();
            releaseWork.Set();

            await first.WaitAsync(TestTimeout);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled).WaitAsync(TestTimeout);
            await stopped.WaitAsync(TestTimeout);
            Assert.False(queuedWorkRan);
        }
        finally
        {
            releaseWork.Set();
            await worker.DisposeAsync().AsTask().WaitAsync(TestTimeout);
        }
    }

    [Fact]
    public async Task Worker_settles_throwing_work_and_continues_processing()
    {
        var worker = new AuraStaWorker();

        try
        {
            var failed = worker.InvokeAsync<int>(
                () => throw new InvalidOperationException("work failed"),
                CancellationToken.None).AsTask();
            var following = worker.InvokeAsync(() => 42, CancellationToken.None).AsTask();

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => failed).WaitAsync(TestTimeout);
            Assert.Equal("work failed", exception.Message);
            Assert.Equal(42, await following.WaitAsync(TestTimeout));
        }
        finally
        {
            await worker.DisposeAsync().AsTask().WaitAsync(TestTimeout);
        }
    }

    [Fact]
    public async Task Worker_self_disposal_completes_only_after_its_thread_stops()
    {
        var worker = new AuraStaWorker();
        Task? selfDisposal = null;
        var completedInsideWorker = true;

        try
        {
            await worker.InvokeAsync(
                () =>
                {
                    selfDisposal = worker.DisposeAsync().AsTask();
                    completedInsideWorker = selfDisposal.IsCompleted;
                },
                CancellationToken.None).AsTask().WaitAsync(TestTimeout);

            Assert.False(completedInsideWorker);
            await Assert.IsAssignableFrom<Task>(selfDisposal).WaitAsync(TestTimeout);
        }
        finally
        {
            await worker.DisposeAsync().AsTask().WaitAsync(TestTimeout);
        }
    }

    [Fact]
    public async Task Backend_dispose_closes_admission_while_an_accepted_acquire_drains()
    {
        using var acquireStarted = new ManualResetEventSlim();
        using var releaseAcquire = new ManualResetEventSlim();
        var fake = new FakeAuraSdkFacade(
            ExpectedDevices,
            () =>
            {
                acquireStarted.Set();
                WaitOrThrow(releaseAcquire, nameof(releaseAcquire));
            });
        var backend = new AuraLightingBackend(() => fake);

        try
        {
            var acceptedAcquire = backend.AcquireAsync(CancellationToken.None).AsTask();
            Assert.True(acquireStarted.Wait(TestTimeout));
            var disposal = backend.DisposeAsync().AsTask();
            var rejectedAcquire = backend.AcquireAsync(CancellationToken.None).AsTask();
            releaseAcquire.Set();

            await acceptedAcquire.WaitAsync(TestTimeout);
            await disposal.WaitAsync(TestTimeout);
            await Assert.ThrowsAsync<ObjectDisposedException>(() => rejectedAcquire).WaitAsync(TestTimeout);
            Assert.Equal(["Acquire", "Release", "Dispose"], fake.Lifecycle);
        }
        finally
        {
            releaseAcquire.Set();
            await backend.DisposeAsync().AsTask().WaitAsync(TestTimeout);
        }
    }

    [Fact]
    public async Task Backend_dispose_rejects_an_acquire_paused_before_worker_admission()
    {
        using var staleAcquirePaused = new ManualResetEventSlim();
        using var releaseStaleAcquire = new ManualResetEventSlim();
        using var admissionAttempted = new ManualResetEventSlim();
        using var cleanupStarted = new ManualResetEventSlim();
        using var releaseCleanup = new ManualResetEventSlim();
        var pauseAcquire = false;
        var facadesCreated = 0;
        IAuraSdkFacade CreateFacade()
        {
            var creationNumber = Interlocked.Increment(ref facadesCreated);
            return new FakeAuraSdkFacade(
                ExpectedDevices,
                releaseAction: creationNumber == 1
                    ? () =>
                    {
                        cleanupStarted.Set();
                        WaitOrThrow(releaseCleanup, nameof(releaseCleanup));
                    }
                    : null);
        }

        var backend = new AuraLightingBackend(
            CreateFacade,
            beforeAcquireAdmission: () =>
            {
                if (!Volatile.Read(ref pauseAcquire))
                {
                    return;
                }

                staleAcquirePaused.Set();
                WaitOrThrow(releaseStaleAcquire, nameof(releaseStaleAcquire));
            },
            afterAcquireAdmission: admissionAttempted.Set);

        try
        {
            await backend.AcquireAsync(CancellationToken.None).AsTask().WaitAsync(TestTimeout);
            admissionAttempted.Reset();
            Volatile.Write(ref pauseAcquire, true);
            var staleAcquire = Task.Run(
                async () => await backend.AcquireAsync(CancellationToken.None).AsTask().WaitAsync(TestTimeout));
            Assert.True(staleAcquirePaused.Wait(TestTimeout));

            var disposal = backend.DisposeAsync().AsTask();
            Assert.True(cleanupStarted.Wait(TestTimeout));
            releaseStaleAcquire.Set();
            Assert.True(admissionAttempted.Wait(TestTimeout));
            releaseCleanup.Set();

            await Assert.ThrowsAsync<ObjectDisposedException>(
                () => staleAcquire.WaitAsync(TestTimeout)).WaitAsync(TestTimeout);
            await disposal.WaitAsync(TestTimeout);
            Assert.Equal(1, Volatile.Read(ref facadesCreated));
        }
        finally
        {
            releaseStaleAcquire.Set();
            releaseCleanup.Set();
            await backend.DisposeAsync().AsTask().WaitAsync(TestTimeout);
        }
    }

    [Fact]
    public async Task Facade_release_attempts_all_cleanup_and_preserves_the_first_failure()
    {
        var worker = new AuraStaWorker();
        var devices = ExpectedDevices.Select(device => new FakeComDevice(device.Name, device.LightCount)).ToArray();
        var collection = new FakeComDeviceCollection(devices);
        var sdk = new FakeComSdk(collection)
        {
            ReleaseControlException = new InvalidOperationException("release control failed")
        };
        var firstFailingChild = devices[^1];
        var releaseAttempts = new List<object>();
        var facade = new AuraSdkFacade(
            () => sdk,
            value =>
            {
                releaseAttempts.Add(value);
                if (ReferenceEquals(value, firstFailingChild))
                {
                    throw new InvalidOperationException("child release failed");
                }

                if (ReferenceEquals(value, sdk))
                {
                    throw new InvalidOperationException("sdk release failed");
                }
            });

        try
        {
            await worker.InvokeAsync(facade.Acquire, CancellationToken.None).AsTask().WaitAsync(TestTimeout);
            _ = await worker.InvokeAsync(facade.Enumerate, CancellationToken.None).AsTask().WaitAsync(TestTimeout);
            releaseAttempts.Clear();

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => worker.InvokeAsync(facade.Release, CancellationToken.None).AsTask()).WaitAsync(TestTimeout);

            Assert.Equal("child release failed", exception.Message);
            Assert.Equal(1, sdk.ReleaseControlCount);
            Assert.All(devices, device => Assert.Contains(device, releaseAttempts));
            Assert.Contains(collection, releaseAttempts);
            Assert.Contains(sdk, releaseAttempts);
            await worker.InvokeAsync(facade.Release, CancellationToken.None).AsTask().WaitAsync(TestTimeout);
            await worker.InvokeAsync(facade.Dispose, CancellationToken.None).AsTask().WaitAsync(TestTimeout);
            Assert.Equal(1, sdk.ReleaseControlCount);
        }
        finally
        {
            await worker.DisposeAsync().AsTask().WaitAsync(TestTimeout);
        }
    }

    private static void WaitOrThrow(ManualResetEventSlim signal, string signalName)
    {
        if (!signal.Wait(TestTimeout))
        {
            throw new TimeoutException($"Timed out waiting for test signal '{signalName}'.");
        }
    }

    private sealed class FakeAuraSdkFacade(
        IEnumerable<LightingDevice> devices,
        Action? acquireAction = null,
        Action? releaseAction = null) : IAuraSdkFacade
    {
        private readonly IReadOnlyList<LightingDevice> _devices = devices.ToArray();

        public IReadOnlyList<LightingDevice> Devices => _devices;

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
            acquireAction?.Invoke();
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

        public void ApplyAll(RgbColor color)
        {
            ObserveThread();
            foreach (var device in _devices)
            {
                Applications.Enqueue((device.Name, color));
            }
        }

        public void Release()
        {
            ObserveThread();
            ReleaseCount++;
            Lifecycle.Add("Release");
            releaseAction?.Invoke();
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

    public sealed class FakeComSdk(FakeComDeviceCollection devices)
    {
        public Exception? ReleaseControlException { get; init; }

        public int ReleaseControlCount { get; private set; }

        public void SwitchMode()
        {
        }

        public FakeComDeviceCollection Enumerate(uint mode) => devices;

        public void ReleaseControl(uint mode)
        {
            ReleaseControlCount++;
            if (ReleaseControlException is not null)
            {
                throw ReleaseControlException;
            }
        }
    }

    public sealed class FakeComDeviceCollection(IReadOnlyList<FakeComDevice> devices)
    {
        public List<int> RequestedIndices { get; } = [];

        public int Count => devices.Count;

        public FakeComDevice Item(int index)
        {
            RequestedIndices.Add(index);
            return devices[index];
        }
    }

    public sealed class FakeComDevice(string name, int lightCount)
    {
        public string Name => name;

        public FakeComLightCollection Lights { get; } = new(lightCount);

        public int ApplyCount { get; private set; }

        public void Apply()
        {
            ApplyCount++;
        }
    }

    public sealed class FakeComLightCollection(int lightCount)
    {
        private readonly FakeComLight[] _lights = Enumerable.Range(0, lightCount)
            .Select(_ => new FakeComLight())
            .ToArray();

        public IReadOnlyList<FakeComLight> Items => _lights;

        public List<int> RequestedIndices { get; } = [];

        public int Count => _lights.Length;

        public FakeComLight Item(int index)
        {
            RequestedIndices.Add(index);
            return _lights[index];
        }
    }

    public sealed class FakeComLight
    {
        public byte Red { get; set; }

        public byte Green { get; set; }

        public byte Blue { get; set; }
    }
}
