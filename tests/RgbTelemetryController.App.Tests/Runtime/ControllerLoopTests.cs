using RgbTelemetryController.App.Configuration;
using RgbTelemetryController.App.Lighting;
using RgbTelemetryController.App.Runtime;
using RgbTelemetryController.Core.Abstractions;
using RgbTelemetryController.Core.Color;
using RgbTelemetryController.Core.Configuration;
using RgbTelemetryController.Core.Lighting;
using RgbTelemetryController.Core.Telemetry;

namespace RgbTelemetryController.App.Tests.Runtime;

public sealed class ControllerLoopTests
{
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
        Assert.Equal(2, fixture.Telemetry.ReadCount);
        var notification = Assert.Single(fixture.Notifications.Items);
        Assert.Equal("conflict:icue", notification.Key);
        Assert.Contains("iCUE", notification.Message, StringComparison.Ordinal);
        Assert.False(fixture.Controller.GetStateSnapshot().IsSuspended);
    }

    [Fact]
    public async Task Release_failure_during_conflict_requires_reacquisition_before_output_resumes()
    {
        var fixture = ControllerFixture.Create();
        await fixture.Controller.RunIterationAsync(fixture.Now, CancellationToken.None);
        fixture.Lighting.ReleaseErrorsRemaining = 1;
        fixture.Processes.Set("iCUE");

        await fixture.Controller.RunIterationAsync(fixture.Now.AddSeconds(1), CancellationToken.None);
        fixture.Processes.Set();
        await fixture.Controller.RunIterationAsync(fixture.Now.AddSeconds(2), CancellationToken.None);

        Assert.Equal(2, fixture.Lighting.AcquireCount);
        Assert.Equal(1, fixture.Lighting.ReleaseCount);
        Assert.Equal(2, fixture.Lighting.Applied.Count);
        Assert.True(fixture.Lighting.IsAcquired);
        Assert.True(fixture.Controller.GetStateSnapshot().IsLightingAcquired);
    }

    [Fact]
    public async Task Normal_iteration_applies_dynamic_frame_after_acquisition()
    {
        var fixture = ControllerFixture.Create(new RawTelemetry(70, 60, 10, 90));

        await fixture.Controller.RunIterationAsync(fixture.Now, CancellationToken.None);

        Assert.Equal(1, fixture.Lighting.AcquireCount);
        var applied = Assert.Single(fixture.Lighting.Applied);
        Assert.Equal(fixture.Config.Channels, applied.Mapping);
        Assert.Equal(
            new LightingFrame(RgbColor.Yellow, RgbColor.Green, RgbColor.Yellow, RgbColor.Red, RgbColor.Yellow),
            applied.Frame);
    }

    [Fact]
    public async Task Configured_gradient_high_endpoints_bypass_smoothing_for_temperature_and_load()
    {
        var config = ControllerFixture.DefaultConfig with
        {
            TemperatureGradient =
            [
                new(35, RgbColor.Blue),
                new(50, RgbColor.Green),
                new(65, RgbColor.Yellow),
                new(75, RgbColor.Red)
            ],
            LoadGradient =
            [
                new(10, RgbColor.Green),
                new(40, RgbColor.Yellow),
                new(80, RgbColor.Red)
            ]
        };
        var fixture = ControllerFixture.Create(
            new RawTelemetry(35, 35, 10, 10),
            config);
        await fixture.Controller.RunIterationAsync(fixture.Now, CancellationToken.None);
        fixture.Telemetry.Current = new RawTelemetry(75, 75, 80, 80);

        await fixture.Controller.RunIterationAsync(
            fixture.Now.AddSeconds(1),
            CancellationToken.None);

        Assert.All(
            fixture.Lighting.Applied[^1].Frame.AllColors,
            color => Assert.Equal(RgbColor.Red, color));
    }

    [Fact]
    public async Task Telemetry_exception_is_logged_as_missing_and_a_future_iteration_continues()
    {
        var fixture = ControllerFixture.Create(new RawTelemetry(70, 60, 10, 90));
        await fixture.Controller.RunIterationAsync(fixture.Now, CancellationToken.None);
        fixture.Telemetry.NextError = new InvalidOperationException("sensitive sensor detail");

        await fixture.Controller.RunIterationAsync(fixture.Now.AddSeconds(1), CancellationToken.None);
        fixture.Telemetry.Current = new RawTelemetry(85, 85, 90, 90);
        await fixture.Controller.RunIterationAsync(fixture.Now.AddSeconds(2), CancellationToken.None);

        Assert.Equal(3, fixture.Lighting.Applied.Count);
        Assert.Equal(
            new LightingFrame(RgbColor.Red, RgbColor.Red, RgbColor.Red, RgbColor.Red, RgbColor.Red),
            fixture.Lighting.Applied[^1].Frame);
        var entry = Assert.Single(fixture.Logger.Entries);
        Assert.Equal("telemetry-read", entry.EventName);
        Assert.Equal(nameof(InvalidOperationException), entry.ErrorType);
        Assert.DoesNotContain("sensitive sensor detail", entry.EventName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_for_eleven_seconds_applies_purple_and_notifies_each_metric_once()
    {
        var fixture = ControllerFixture.Create(new RawTelemetry(70, 60, 10, 90));
        await fixture.Controller.RunIterationAsync(fixture.Now, CancellationToken.None);
        fixture.Telemetry.Current = new RawTelemetry(null, null, null, null);

        await fixture.Controller.RunIterationAsync(fixture.Now.AddSeconds(11), CancellationToken.None);
        await fixture.Controller.RunIterationAsync(fixture.Now.AddSeconds(12), CancellationToken.None);

        var purple = new LightingFrame(
            RgbColor.DimPurple,
            RgbColor.DimPurple,
            RgbColor.DimPurple,
            RgbColor.DimPurple,
            RgbColor.DimPurple);
        Assert.Equal(purple, fixture.Lighting.Applied[^1].Frame);
        Assert.Equal(4, fixture.Notifications.Items.Count);
        Assert.Contains(fixture.Notifications.Items, item => item.Message.Contains("CPU package temperature", StringComparison.Ordinal));
        Assert.Contains(fixture.Notifications.Items, item => item.Message.Contains("GPU core temperature", StringComparison.Ordinal));
        Assert.Contains(fixture.Notifications.Items, item => item.Message.Contains("CPU load", StringComparison.Ordinal));
        Assert.Contains(fixture.Notifications.Items, item => item.Message.Contains("GPU load", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Two_consecutive_valid_samples_recover_missing_metrics()
    {
        var fixture = ControllerFixture.Create(new RawTelemetry(70, 60, 10, 90));
        await fixture.Controller.RunIterationAsync(fixture.Now, CancellationToken.None);
        fixture.Telemetry.Current = new RawTelemetry(null, null, null, null);
        await fixture.Controller.RunIterationAsync(fixture.Now.AddSeconds(11), CancellationToken.None);
        fixture.Telemetry.Current = new RawTelemetry(50, 50, 50, 50);

        await fixture.Controller.RunIterationAsync(fixture.Now.AddSeconds(12), CancellationToken.None);
        var firstRecoveryFrame = fixture.Lighting.Applied[^1].Frame;
        await fixture.Controller.RunIterationAsync(fixture.Now.AddSeconds(13), CancellationToken.None);

        Assert.All(firstRecoveryFrame.AllColors, color => Assert.Equal(RgbColor.DimPurple, color));
        Assert.Equal(
            new LightingFrame(RgbColor.Green, RgbColor.Yellow, RgbColor.Green, RgbColor.Yellow, RgbColor.Green),
            fixture.Lighting.Applied[^1].Frame);
        var state = fixture.Controller.GetStateSnapshot();
        Assert.Equal(50, state.CpuPackageC);
        Assert.Equal(50, state.GpuCoreC);
        Assert.Equal(50, state.CpuLoadPercent);
        Assert.Equal(50, state.GpuLoadPercent);
    }

    [Fact]
    public async Task Missing_channels_skip_acquisition_and_output_without_guessing_a_mapping()
    {
        var fixture = ControllerFixture.Create(
            config: ControllerFixture.DefaultConfig with { Channels = null });

        await fixture.Controller.RunIterationAsync(fixture.Now, CancellationToken.None);

        Assert.Equal(1, fixture.Telemetry.ReadCount);
        Assert.Equal(0, fixture.Lighting.AcquireCount);
        Assert.Empty(fixture.Lighting.Applied);
    }

    [Fact]
    public async Task All_off_without_channel_mapping_acquires_and_blacks_out_all_devices()
    {
        var fixture = ControllerFixture.Create(
            config: ControllerFixture.DefaultConfig with
            {
                LastMode = OperatingMode.AllOff,
                Channels = null
            });

        await fixture.Controller.RunIterationAsync(fixture.Now, CancellationToken.None);

        Assert.Equal(1, fixture.Lighting.AcquireCount);
        Assert.Equal(1, fixture.Lighting.BlackoutCount);
        Assert.Empty(fixture.Lighting.Applied);
        Assert.True(fixture.Controller.GetStateSnapshot().IsLightingAcquired);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Identification_suspends_before_Aura_access_when_a_conflict_is_running(
        bool configured)
    {
        var config = ControllerFixture.DefaultConfig with
        {
            Channels = configured ? ControllerFixture.DefaultConfig.Channels : null
        };
        var fixture = ControllerFixture.Create(config: config);
        if (configured)
        {
            await fixture.Controller.RunIterationAsync(fixture.Now, CancellationToken.None);
        }

        var acquireCountBeforeConflict = fixture.Lighting.AcquireCount;
        var dialogCalls = 0;
        fixture.Processes.Set("iCUE");

        var identified = await fixture.Controller.IdentifyChannelsAsync(
            _ =>
            {
                dialogCalls++;
                return ValueTask.FromResult(ControllerFixture.DefaultConfig.Channels);
            },
            CancellationToken.None);

        Assert.False(identified);
        Assert.Equal(0, dialogCalls);
        Assert.Equal(0, fixture.Lighting.IdentifyCount);
        Assert.Equal(acquireCountBeforeConflict, fixture.Lighting.AcquireCount);
        Assert.Equal(configured ? 1 : 0, fixture.Lighting.ReleaseCount);
        Assert.False(fixture.Lighting.IsAcquired);
        var state = fixture.Controller.GetStateSnapshot();
        Assert.True(state.IsSuspended);
        Assert.Equal("iCUE", state.Conflict);
        Assert.Equal("conflict:icue", Assert.Single(fixture.Notifications.Items).Key);
    }

    [Fact]
    public async Task Updated_mode_is_used_by_output_and_state_snapshot()
    {
        var fixture = ControllerFixture.Create(new RawTelemetry(70, 60, 10, 90));

        await fixture.Controller.SetModeAsync(OperatingMode.InteriorOnly, CancellationToken.None);
        await fixture.Controller.RunIterationAsync(fixture.Now, CancellationToken.None);

        Assert.Equal(OperatingMode.InteriorOnly, fixture.Controller.GetStateSnapshot().Mode);
        Assert.Equal(
            new LightingFrame(RgbColor.Black, RgbColor.Green, RgbColor.Yellow, RgbColor.Red, RgbColor.Yellow),
            fixture.Lighting.Applied[^1].Frame);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => fixture.Controller.SetModeAsync((OperatingMode)99, CancellationToken.None).AsTask());
    }

    [Fact]
    public async Task Mode_update_waits_for_inflight_apply_and_prevents_later_stale_output()
    {
        var fixture = ControllerFixture.Create(new RawTelemetry(70, 60, 10, 90));
        fixture.Lighting.BlockNextApply();
        var iteration = fixture.Controller.RunIterationAsync(fixture.Now, CancellationToken.None).AsTask();
        await fixture.Lighting.ApplyStarted;

        var modeUpdate = fixture.Controller
            .SetModeAsync(OperatingMode.InteriorOnly, CancellationToken.None)
            .AsTask();

        Assert.False(modeUpdate.IsCompleted);
        fixture.Lighting.ReleaseApply();
        await iteration;
        await modeUpdate;

        Assert.Single(fixture.Lighting.Applied);
        Assert.Equal(RgbColor.Yellow, fixture.Lighting.Applied[0].Frame.Front);
        Assert.Equal(OperatingMode.InteriorOnly, fixture.Controller.GetStateSnapshot().Mode);

        await fixture.Controller.RunIterationAsync(fixture.Now.AddSeconds(1), CancellationToken.None);

        Assert.Equal(2, fixture.Lighting.Applied.Count);
        Assert.Equal(RgbColor.Black, fixture.Lighting.Applied[1].Frame.Front);
    }

    [Fact]
    public async Task Apply_occurs_only_after_a_successful_acquisition()
    {
        var fixture = ControllerFixture.Create();
        fixture.Lighting.AcquireErrorsRemaining = 1;

        await fixture.Controller.RunIterationAsync(fixture.Now, CancellationToken.None);
        await fixture.Controller.RunIterationAsync(fixture.Now.AddSeconds(1), CancellationToken.None);

        Assert.Equal(2, fixture.Lighting.AcquireCount);
        Assert.Single(fixture.Lighting.Applied);
        Assert.Contains(fixture.Logger.Entries, entry => entry.EventName == "lighting-acquire");
    }

    [Fact]
    public async Task Concurrent_iterations_are_serialized()
    {
        var fixture = ControllerFixture.Create();
        fixture.Telemetry.BlockNextRead();

        var first = fixture.Controller.RunIterationAsync(fixture.Now, CancellationToken.None).AsTask();
        await fixture.Telemetry.ReadStarted;
        var second = fixture.Controller.RunIterationAsync(fixture.Now.AddSeconds(1), CancellationToken.None).AsTask();

        Assert.Equal(1, fixture.Telemetry.ReadCount);
        fixture.Telemetry.ReleaseRead();
        await Task.WhenAll(first, second);

        Assert.Equal(1, fixture.Telemetry.MaximumConcurrentReads);
        Assert.Equal(1, fixture.Lighting.AcquireCount);
        Assert.Equal(2, fixture.Lighting.Applied.Count);
    }

    [Fact]
    public async Task Throwing_conflict_notifier_does_not_block_release_or_repeat_the_attempt()
    {
        var fixture = ControllerFixture.Create();
        await fixture.Controller.RunIterationAsync(fixture.Now, CancellationToken.None);
        fixture.Notifications.Throw = true;
        fixture.Processes.Set("iCUE");

        await fixture.Controller.RunIterationAsync(fixture.Now.AddSeconds(1), CancellationToken.None);
        await fixture.Controller.RunIterationAsync(fixture.Now.AddSeconds(2), CancellationToken.None);

        Assert.Equal(1, fixture.Notifications.AttemptCount);
        Assert.Equal(1, fixture.Lighting.ReleaseCount);
        Assert.True(fixture.Controller.GetStateSnapshot().IsSuspended);
        Assert.Contains(fixture.Logger.Entries, entry => entry.EventName == "notification");
    }

    [Fact]
    public async Task Throwing_missing_sensor_notifier_does_not_block_other_metrics_or_purple_output()
    {
        var fixture = ControllerFixture.Create(new RawTelemetry(70, 60, 10, 90));
        await fixture.Controller.RunIterationAsync(fixture.Now, CancellationToken.None);
        fixture.Notifications.Throw = true;
        fixture.Telemetry.Current = new RawTelemetry(null, null, null, null);

        await fixture.Controller.RunIterationAsync(fixture.Now.AddSeconds(11), CancellationToken.None);
        await fixture.Controller.RunIterationAsync(fixture.Now.AddSeconds(12), CancellationToken.None);

        Assert.Equal(4, fixture.Notifications.AttemptCount);
        Assert.All(fixture.Lighting.Applied[^1].Frame.AllColors, color => Assert.Equal(RgbColor.DimPurple, color));
    }

    [Fact]
    public async Task Throwing_logger_does_not_terminate_timed_loop_or_stop_future_iterations()
    {
        var timeProvider = new ManualTimeProvider(ControllerFixture.FixedNow);
        var fixture = ControllerFixture.Create(
            new RawTelemetry(85, 85, 90, 90),
            timeProvider: timeProvider);
        fixture.Logger.Throw = true;
        fixture.Telemetry.NextError = new InvalidOperationException("sensor failed");
        using var cancellation = new CancellationTokenSource();
        var secondApply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Lighting.AfterApply = () =>
        {
            if (fixture.Lighting.Applied.Count == 2)
            {
                secondApply.TrySetResult();
                cancellation.Cancel();
            }
        };

        var run = fixture.Controller.RunAsync(cancellation.Token);
        timeProvider.Advance(TimeSpan.FromSeconds(1));
        await secondApply.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await run;

        Assert.Equal(2, fixture.Telemetry.ReadCount);
        Assert.Equal(2, fixture.Lighting.Applied.Count);
        Assert.Equal(1, fixture.Logger.AttemptCount);
        Assert.Equal(1, fixture.Lighting.ReleaseCount);
    }

    [Fact]
    public async Task Timed_loop_runs_immediately_and_cancellation_releases_without_logging_an_error()
    {
        var fixture = ControllerFixture.Create();
        using var cancellation = new CancellationTokenSource();
        fixture.Lighting.AfterApply = cancellation.Cancel;

        await fixture.Controller.RunAsync(cancellation.Token);

        Assert.Single(fixture.Lighting.Applied);
        Assert.Equal(1, fixture.Lighting.ReleaseCount);
        Assert.Empty(fixture.Logger.Entries);
    }

    [Fact]
    public async Task Shutdown_release_failure_leaves_runtime_reacquire_ready()
    {
        var fixture = ControllerFixture.Create();
        using var cancellation = new CancellationTokenSource();
        fixture.Lighting.ReleaseErrorsRemaining = 1;
        fixture.Lighting.AfterApply = cancellation.Cancel;

        await fixture.Controller.RunAsync(cancellation.Token);
        fixture.Lighting.AfterApply = null;
        await fixture.Controller.RunIterationAsync(fixture.Now.AddSeconds(1), CancellationToken.None);

        Assert.Equal(2, fixture.Lighting.AcquireCount);
        Assert.Equal(2, fixture.Lighting.Applied.Count);
        Assert.True(fixture.Controller.GetStateSnapshot().IsLightingAcquired);
    }

    [Fact]
    public async Task Canceled_release_preserves_ownership_so_shutdown_retries_without_cancellation()
    {
        var timeProvider = new ManualTimeProvider(ControllerFixture.FixedNow);
        var fixture = ControllerFixture.Create(timeProvider: timeProvider);
        using var cancellation = new CancellationTokenSource();
        fixture.Lighting.CancelNextReleaseWithoutClearing = true;
        fixture.Lighting.BeforeCanceledRelease = cancellation.Cancel;

        var run = fixture.Controller.RunAsync(cancellation.Token);
        fixture.Processes.Set("iCUE");
        timeProvider.Advance(TimeSpan.FromSeconds(1));
        await run;

        Assert.Equal(2, fixture.Lighting.ReleaseCount);
        Assert.False(fixture.Lighting.IsAcquired);
        Assert.False(fixture.Controller.GetStateSnapshot().IsLightingAcquired);
        Assert.Empty(fixture.Logger.Entries);
    }

    [Fact]
    public async Task Unrelated_release_cancellation_is_contained_logged_and_requires_reacquisition()
    {
        var fixture = ControllerFixture.Create();
        await fixture.Controller.RunIterationAsync(fixture.Now, CancellationToken.None);
        using var callerCancellation = new CancellationTokenSource();
        using var unrelatedCancellation = new CancellationTokenSource();
        unrelatedCancellation.Cancel();
        fixture.Lighting.ThrowUnrelatedCancellationNextRelease = true;
        fixture.Lighting.UnrelatedReleaseCancellationToken = unrelatedCancellation.Token;
        fixture.Lighting.BeforeCanceledRelease = callerCancellation.Cancel;
        fixture.Processes.Set("iCUE");

        await fixture.Controller.RunIterationAsync(
            fixture.Now.AddSeconds(1),
            callerCancellation.Token);

        Assert.True(callerCancellation.IsCancellationRequested);
        Assert.False(fixture.Controller.GetStateSnapshot().IsLightingAcquired);
        var log = Assert.Single(fixture.Logger.Entries);
        Assert.Equal("lighting-release", log.EventName);
        Assert.Equal(nameof(OperationCanceledException), log.ErrorType);

        fixture.Processes.Set();
        await fixture.Controller.RunIterationAsync(fixture.Now.AddSeconds(2), CancellationToken.None);

        Assert.Equal(2, fixture.Lighting.AcquireCount);
        Assert.Equal(2, fixture.Lighting.Applied.Count);
    }

    [Fact]
    public async Task Aura_device_mismatch_notifies_releases_invalidates_blocks_and_recovers_once()
    {
        string[] allowedDevices =
        [
            "Vga 1",
            "Mainboard_Master",
            "AddressableStrip 1",
            "AddressableStrip 2",
            "AddressableStrip 3"
        ];
        string[] currentDevices =
        [
            "Vga 1",
            "Mainboard_Master",
            "AddressableStrip 1",
            "AddressableStrip 2",
            "AddressableStrip Renamed"
        ];
        var fixture = ControllerFixture.Create();
        fixture.Lighting.NextApplyMismatch = new AuraDeviceMismatchException(
            ["AddressableStrip 3"],
            allowedDevices,
            currentDevices);

        await fixture.Controller.RunIterationAsync(fixture.Now, CancellationToken.None);

        Assert.False(fixture.Lighting.IsAcquired);
        Assert.Equal(1, fixture.Lighting.ReleaseCount);
        Assert.Null(fixture.Controller.GetConfigSnapshot().Channels);
        Assert.Null(fixture.ConfigStore.Current.Channels);
        var invalidated = Assert.Single(fixture.ConfigStore.Saved);
        Assert.Null(invalidated.Channels);
        var notification = Assert.Single(fixture.Notifications.Items);
        Assert.Equal("aura-device-mismatch", notification.Key);
        Assert.All(allowedDevices, name => Assert.Contains(name, notification.Message, StringComparison.Ordinal));
        Assert.All(currentDevices, name => Assert.Contains(name, notification.Message, StringComparison.Ordinal));

        await fixture.Controller.RunIterationAsync(fixture.Now.AddSeconds(1), CancellationToken.None);

        Assert.Equal(1, fixture.Lighting.ApplyAttempts);
        Assert.Equal(1, fixture.Lighting.AcquireCount);
        Assert.Single(fixture.Notifications.Items);

        var recoveredMapping = new ChannelMapping(
            ArgbChannel.Strip2,
            ArgbChannel.Strip3,
            ArgbChannel.Strip1);
        var identified = await fixture.Controller.IdentifyChannelsAsync(
            async cancellationToken =>
            {
                await fixture.ConfigStore.SaveAsync(
                    fixture.ConfigStore.Current with { Channels = recoveredMapping },
                    cancellationToken);
                return recoveredMapping;
            },
            CancellationToken.None);

        Assert.True(identified);
        Assert.Equal(recoveredMapping, fixture.Controller.GetConfigSnapshot().Channels);
        Assert.Equal(recoveredMapping, fixture.ConfigStore.Current.Channels);
        Assert.Equal(2, fixture.Lighting.AcquireCount);
        Assert.Equal(2, fixture.Lighting.ApplyAttempts);
        Assert.Single(fixture.Lighting.Applied);
        Assert.Single(fixture.Notifications.Items);
        Assert.True(fixture.Lighting.IsAcquired);
    }

    private sealed class ControllerFixture
    {
        public static readonly DateTimeOffset FixedNow = new(2026, 8, 1, 12, 0, 0, TimeSpan.Zero);

        public static ControllerConfig DefaultConfig { get; } = ControllerConfig.CreateDefault() with
        {
            Channels = new ChannelMapping(ArgbChannel.Strip1, ArgbChannel.Strip2, ArgbChannel.Strip3),
            SampleIntervalSeconds = 1,
            SmoothingTimeConstantSeconds = 1,
            SensorHoldSeconds = 10,
            RecoverySampleCount = 2
        };

        private ControllerFixture(
            ControllerLoop controller,
            FakeProcessSnapshotSource processes,
            FakeTelemetrySource telemetry,
            FakeLightingBackend lighting,
            FakeRuntimeNotifier notifications,
            FakeSanitizedAppLogger logger,
            InMemoryConfigStore configStore,
            ControllerConfig config)
        {
            Controller = controller;
            Processes = processes;
            Telemetry = telemetry;
            Lighting = lighting;
            Notifications = notifications;
            Logger = logger;
            ConfigStore = configStore;
            Config = config;
        }

        public ControllerLoop Controller { get; }
        public FakeProcessSnapshotSource Processes { get; }
        public FakeTelemetrySource Telemetry { get; }
        public FakeLightingBackend Lighting { get; }
        public FakeRuntimeNotifier Notifications { get; }
        public FakeSanitizedAppLogger Logger { get; }
        public InMemoryConfigStore ConfigStore { get; }
        public ControllerConfig Config { get; }
        public DateTimeOffset Now => FixedNow;

        public static ControllerFixture Create(
            RawTelemetry? telemetry = null,
            ControllerConfig? config = null,
            TimeProvider? timeProvider = null)
        {
            config ??= DefaultConfig;
            var processes = new FakeProcessSnapshotSource();
            var telemetrySource = new FakeTelemetrySource(telemetry ?? new RawTelemetry(70, 60, 10, 90));
            var lighting = new FakeLightingBackend();
            var notifications = new FakeRuntimeNotifier();
            var logger = new FakeSanitizedAppLogger();
            var configStore = new InMemoryConfigStore(config);
            var controller = new ControllerLoop(
                new ConflictDetector(processes),
                telemetrySource,
                lighting,
                config,
                TelemetryColorPolicy.Create(config),
                notifications,
                logger,
                timeProvider ?? new FixedTimeProvider(FixedNow),
                configStore);
            return new ControllerFixture(
                controller,
                processes,
                telemetrySource,
                lighting,
                notifications,
                logger,
                configStore,
                config);
        }
    }

    private sealed class InMemoryConfigStore(ControllerConfig config) : IControllerConfigStore
    {
        public ControllerConfig Current { get; private set; } = config;

        public List<ControllerConfig> Saved { get; } = [];

        public Task<ControllerConfig> LoadOrCreateAsync(CancellationToken cancellationToken) =>
            Task.FromResult(Current);

        public Task SaveAsync(ControllerConfig updated, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Current = updated;
            Saved.Add(updated);
            return Task.CompletedTask;
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        private ManualTimer? _timer;

        public override DateTimeOffset GetUtcNow() => _now;

        public override ITimer CreateTimer(
            TimerCallback callback,
            object? state,
            TimeSpan dueTime,
            TimeSpan period)
        {
            _timer = new ManualTimer(callback, state);
            return _timer;
        }

        public void Advance(TimeSpan elapsed)
        {
            _now += elapsed;
            (_timer ?? throw new InvalidOperationException("The timer has not been created.")).Fire();
        }
    }

    private sealed class ManualTimer(TimerCallback callback, object? state) : ITimer
    {
        private bool _disposed;

        public bool Change(TimeSpan dueTime, TimeSpan period) => !_disposed;

        public void Dispose() => _disposed = true;

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }

        public void Fire()
        {
            if (!_disposed)
            {
                callback(state);
            }
        }
    }

    private sealed class FakeProcessSnapshotSource : IProcessSnapshotSource
    {
        private string[] _names = [];

        public IReadOnlyList<string> GetProcessNames() => _names;

        public void Set(params string[] names) => _names = names;
    }

    private sealed class FakeTelemetrySource(RawTelemetry telemetry) : IHardwareTelemetrySource
    {
        private TaskCompletionSource? _readStarted;
        private TaskCompletionSource? _releaseRead;
        private int _concurrentReads;

        public RawTelemetry Current { get; set; } = telemetry;
        public Exception? NextError { get; set; }
        public int ReadCount { get; private set; }
        public int MaximumConcurrentReads { get; private set; }
        public Task ReadStarted => _readStarted?.Task ?? Task.CompletedTask;

        public async ValueTask<RawTelemetry> ReadAsync(CancellationToken cancellationToken)
        {
            ReadCount++;
            var concurrentReads = Interlocked.Increment(ref _concurrentReads);
            MaximumConcurrentReads = Math.Max(MaximumConcurrentReads, concurrentReads);
            try
            {
                _readStarted?.TrySetResult();
                if (_releaseRead is not null)
                {
                    await _releaseRead.Task.WaitAsync(cancellationToken);
                    _releaseRead = null;
                }

                if (NextError is { } error)
                {
                    NextError = null;
                    throw error;
                }

                return Current;
            }
            finally
            {
                Interlocked.Decrement(ref _concurrentReads);
            }
        }

        public void BlockNextRead()
        {
            _readStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _releaseRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public void ReleaseRead() => _releaseRead!.TrySetResult();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeLightingBackend : ILightingBackend
    {
        private TaskCompletionSource? _applyStarted;
        private TaskCompletionSource? _releaseApply;

        public int AcquireCount { get; private set; }
        public int IdentifyCount { get; private set; }
        public int BlackoutCount { get; private set; }
        public int ReleaseCount { get; private set; }
        public int AcquireErrorsRemaining { get; set; }
        public int ReleaseErrorsRemaining { get; set; }
        public bool IsAcquired { get; private set; }
        public bool CancelNextReleaseWithoutClearing { get; set; }
        public bool ThrowUnrelatedCancellationNextRelease { get; set; }
        public CancellationToken UnrelatedReleaseCancellationToken { get; set; }
        public Action? BeforeCanceledRelease { get; set; }
        public Action? AfterApply { get; set; }
        public AuraDeviceMismatchException? NextApplyMismatch { get; set; }
        public int ApplyAttempts { get; private set; }
        public List<AppliedLighting> Applied { get; } = [];
        public Task ApplyStarted => _applyStarted?.Task ?? Task.CompletedTask;

        public ValueTask AcquireAsync(CancellationToken cancellationToken)
        {
            AcquireCount++;
            if (AcquireErrorsRemaining > 0)
            {
                AcquireErrorsRemaining--;
                throw new InvalidOperationException("acquire failed");
            }

            IsAcquired = true;
            return ValueTask.CompletedTask;
        }

        public ValueTask<IReadOnlyList<LightingDevice>> EnumerateAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<LightingDevice>>([]);

        public async ValueTask ApplyAsync(LightingFrame frame, ChannelMapping mapping, CancellationToken cancellationToken)
        {
            ApplyAttempts++;
            if (NextApplyMismatch is { } mismatch)
            {
                NextApplyMismatch = null;
                throw mismatch;
            }

            _applyStarted?.TrySetResult();
            if (_releaseApply is not null)
            {
                await _releaseApply.Task.WaitAsync(cancellationToken);
                _releaseApply = null;
            }

            if (!IsAcquired)
            {
                throw new InvalidOperationException("lighting is not acquired");
            }

            Applied.Add(new(frame, mapping));
            AfterApply?.Invoke();
        }

        public ValueTask IdentifyAsync(CancellationToken cancellationToken)
        {
            IdentifyCount++;
            return ValueTask.CompletedTask;
        }

        public ValueTask BlackoutAsync(CancellationToken cancellationToken)
        {
            if (!IsAcquired)
            {
                throw new InvalidOperationException("lighting is not acquired");
            }

            BlackoutCount++;
            AfterApply?.Invoke();
            return ValueTask.CompletedTask;
        }

        public ValueTask ReleaseAsync(CancellationToken cancellationToken)
        {
            ReleaseCount++;
            if (CancelNextReleaseWithoutClearing)
            {
                CancelNextReleaseWithoutClearing = false;
                BeforeCanceledRelease?.Invoke();
                cancellationToken.ThrowIfCancellationRequested();
                throw new OperationCanceledException(cancellationToken);
            }

            if (ThrowUnrelatedCancellationNextRelease)
            {
                ThrowUnrelatedCancellationNextRelease = false;
                BeforeCanceledRelease?.Invoke();
                throw new OperationCanceledException(UnrelatedReleaseCancellationToken);
            }

            IsAcquired = false;
            if (ReleaseErrorsRemaining > 0)
            {
                ReleaseErrorsRemaining--;
                throw new InvalidOperationException("release failed after ownership was cleared");
            }

            return ValueTask.CompletedTask;
        }

        public void BlockNextApply()
        {
            _applyStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _releaseApply = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public void ReleaseApply() => _releaseApply!.TrySetResult();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed record AppliedLighting(LightingFrame Frame, ChannelMapping Mapping);

    private sealed class FakeRuntimeNotifier : IRuntimeNotifier
    {
        public List<Notification> Items { get; } = [];
        public int AttemptCount { get; private set; }
        public bool Throw { get; set; }

        public void Notify(string key, string message)
        {
            AttemptCount++;
            if (Throw)
            {
                throw new InvalidOperationException("notification failed");
            }

            Items.Add(new(key, message));
        }
    }

    private sealed record Notification(string Key, string Message);

    private sealed class FakeSanitizedAppLogger : ISanitizedAppLogger
    {
        public List<LogEntry> Entries { get; } = [];
        public int AttemptCount { get; private set; }
        public bool Throw { get; set; }

        public void LogError(string eventName, string errorType)
        {
            AttemptCount++;
            if (Throw)
            {
                throw new InvalidOperationException("logger failed");
            }

            Entries.Add(new(eventName, errorType));
        }
    }

    private sealed record LogEntry(string EventName, string ErrorType);
}
