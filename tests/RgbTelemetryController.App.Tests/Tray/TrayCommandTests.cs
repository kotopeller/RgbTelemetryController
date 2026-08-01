using RgbTelemetryController.App.Configuration;
using RgbTelemetryController.App.Runtime;
using RgbTelemetryController.App.Tray;
using RgbTelemetryController.Core.Abstractions;
using RgbTelemetryController.Core.Color;
using RgbTelemetryController.Core.Configuration;
using RgbTelemetryController.Core.Lighting;
using RgbTelemetryController.Core.Telemetry;

namespace RgbTelemetryController.App.Tests.Tray;

public sealed class TrayCommandTests
{
    [Theory]
    [InlineData(OperatingMode.Dynamic)]
    [InlineData(OperatingMode.InteriorOnly)]
    [InlineData(OperatingMode.AllOff)]
    public async Task Selecting_mode_persists_and_checks_it(OperatingMode mode)
    {
        var fixture = TrayFixture.Create();

        await fixture.ClickModeAsync(mode);

        Assert.Equal(mode, fixture.Config.LastMode);
        Assert.Equal(mode, Assert.Single(fixture.Store.Saved).LastMode);
        Assert.True(fixture.IsChecked(mode));
    }

    [Fact]
    public async Task Identification_keeps_periodic_output_paused_until_saved_mapping_is_installed()
    {
        var fixture = TrayFixture.Create();
        var savedMapping = new ChannelMapping(ArgbChannel.Strip2, ArgbChannel.Strip3, ArgbChannel.Strip1);
        fixture.Dialog.Block(savedMapping);

        var identification = fixture.Commands.IdentifyChannelsAsync(CancellationToken.None);
        await fixture.Dialog.ShowStarted;
        var periodicIteration = fixture.Controller.RunIterationAsync(fixture.Now, CancellationToken.None).AsTask();
        await Task.Yield();

        Assert.False(periodicIteration.IsCompleted);
        Assert.Equal(["identify"], fixture.Lighting.Events);
        Assert.Empty(fixture.Lighting.Applied);

        fixture.Dialog.Complete();
        Assert.True(await identification);
        await periodicIteration;

        Assert.Equal(savedMapping, fixture.Config.Channels);
        Assert.Equal(savedMapping, Assert.Single(fixture.Store.Saved).Channels);
        Assert.All(fixture.Lighting.Applied, applied => Assert.Equal(savedMapping, applied.Mapping));
        Assert.Equal("identify", fixture.Lighting.Events[0]);
        Assert.All(fixture.Lighting.Events.Skip(1), item => Assert.Equal("apply", item));
    }

    [Fact]
    public async Task Cancel_restores_the_active_mode_without_persisting_mapping()
    {
        var fixture = TrayFixture.Create(mode: OperatingMode.AllOff);
        fixture.Dialog.Result = null;

        Assert.False(await fixture.Commands.IdentifyChannelsAsync(CancellationToken.None));

        Assert.Empty(fixture.Store.Saved);
        var restored = Assert.Single(fixture.Lighting.Applied);
        Assert.Equal(fixture.Config.Channels, restored.Mapping);
        Assert.All(restored.Frame.AllColors, color => Assert.Equal(RgbColor.Black, color));
    }

    [Fact]
    public async Task First_run_cancel_releases_diagnostic_output_and_leaves_mapping_unconfigured()
    {
        var fixture = TrayFixture.Create(configured: false);
        fixture.Dialog.Result = null;

        Assert.False(await fixture.Commands.IdentifyChannelsAsync(CancellationToken.None));

        Assert.Null(fixture.Config.Channels);
        Assert.Empty(fixture.Store.Saved);
        Assert.Equal(1, fixture.Lighting.AcquireCount);
        Assert.Equal(1, fixture.Lighting.ReleaseCount);
        Assert.Empty(fixture.Lighting.Applied);
        Assert.False(fixture.Controller.GetStateSnapshot().IsLightingAcquired);
    }

    [Fact]
    public async Task Dialog_failure_restores_output_and_releases_iteration_serialization()
    {
        var fixture = TrayFixture.Create();
        fixture.Dialog.Error = new InvalidOperationException("dialog failed");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Commands.IdentifyChannelsAsync(CancellationToken.None));
        await fixture.Controller.RunIterationAsync(fixture.Now, CancellationToken.None);

        Assert.Equal(2, fixture.Lighting.Applied.Count);
        Assert.All(fixture.Lighting.Applied, applied => Assert.Equal(fixture.Config.Channels, applied.Mapping));
    }

    [Fact]
    public async Task Dialog_cancellation_uses_uncancelled_cleanup_and_releases_iteration_serialization()
    {
        var fixture = TrayFixture.Create(configured: false);
        fixture.Dialog.Block(null);
        using var cancellation = new CancellationTokenSource();
        var identification = fixture.Commands.IdentifyChannelsAsync(cancellation.Token);
        await fixture.Dialog.ShowStarted;

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => identification);
        await fixture.Controller.RunIterationAsync(fixture.Now, CancellationToken.None);
        Assert.Equal(1, fixture.Lighting.ReleaseCount);
        Assert.False(fixture.Controller.GetStateSnapshot().IsLightingAcquired);
    }

    [Fact]
    public void Menu_definition_has_the_required_order()
    {
        Assert.Equal(
            [
                "Dynamic",
                "Interior only",
                "All off",
                null,
                "Identify ARGB channels",
                "Open log",
                null,
                "Exit"
            ],
            TrayMenuDefinition.Labels);
    }

    [Fact]
    public void Tooltip_is_bounded_and_contains_the_latest_summary()
    {
        var state = new ControllerRuntimeState(
            OperatingMode.InteriorOnly,
            150,
            -50,
            100,
            0,
            false,
            null,
            true);

        var tooltip = TrayTooltip.Format(state);

        Assert.True(tooltip.Length <= TrayTooltip.MaximumLength);
        Assert.Contains("Interior only", tooltip);
        Assert.Contains("CPU 150°C", tooltip);
        Assert.Contains("GPU -50°C", tooltip);
        Assert.Contains("CPU 100%", tooltip);
        Assert.Contains("GPU 0%", tooltip);
    }

    private sealed class TrayFixture
    {
        public static readonly DateTimeOffset FixedNow = new(2026, 8, 1, 12, 0, 0, TimeSpan.Zero);

        private TrayFixture(
            ControllerLoop controller,
            TrayCommandModel commands,
            InMemoryConfigStore store,
            FakeLightingBackend lighting,
            FakeDialog dialog)
        {
            Controller = controller;
            Commands = commands;
            Store = store;
            Lighting = lighting;
            Dialog = dialog;
        }

        public ControllerLoop Controller { get; }
        public TrayCommandModel Commands { get; }
        public InMemoryConfigStore Store { get; }
        public FakeLightingBackend Lighting { get; }
        public FakeDialog Dialog { get; }
        public ControllerConfig Config => Commands.Config;
        public DateTimeOffset Now => FixedNow;

        public static TrayFixture Create(
            OperatingMode mode = OperatingMode.Dynamic,
            bool configured = true)
        {
            ChannelMapping? channels = configured
                ? new(ArgbChannel.Strip1, ArgbChannel.Strip2, ArgbChannel.Strip3)
                : null;
            var config = ControllerConfig.CreateDefault() with
            {
                LastMode = mode,
                Channels = channels,
                SmoothingTimeConstantSeconds = 1,
                SensorHoldSeconds = 10,
                RecoverySampleCount = 2
            };
            var lighting = new FakeLightingBackend();
            var controller = new ControllerLoop(
                new ConflictDetector(new EmptyProcessSource()),
                new FakeTelemetrySource(),
                lighting,
                config,
                TelemetryColorPolicy.CreateDefault(),
                new SilentNotifier(),
                new SilentLogger(),
                new FixedTimeProvider(FixedNow));
            var store = new InMemoryConfigStore(config);
            var dialog = new FakeDialog { Result = config.Channels };
            var commands = new TrayCommandModel(controller, store, dialog, config);
            return new(controller, commands, store, lighting, dialog);
        }

        public Task ClickModeAsync(OperatingMode mode) =>
            Commands.SelectModeAsync(mode, CancellationToken.None);

        public bool IsChecked(OperatingMode mode) => Commands.IsModeChecked(mode);
    }

    private sealed class InMemoryConfigStore(ControllerConfig initial) : IControllerConfigStore
    {
        public ControllerConfig Current { get; private set; } = initial;
        public List<ControllerConfig> Saved { get; } = [];

        public Task<ControllerConfig> LoadOrCreateAsync(CancellationToken cancellationToken) =>
            Task.FromResult(Current);

        public Task SaveAsync(ControllerConfig config, CancellationToken cancellationToken)
        {
            Current = config;
            Saved.Add(config);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeDialog : IChannelMappingDialog
    {
        private TaskCompletionSource<ChannelMapping?>? _completion;
        private readonly TaskCompletionSource _showStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ChannelMapping? Result { get; set; }
        public Exception? Error { get; set; }
        public Task ShowStarted => _showStarted.Task;

        public ValueTask<ChannelMapping?> ShowAsync(
            ChannelMapping? current,
            CancellationToken cancellationToken)
        {
            _showStarted.TrySetResult();
            if (Error is not null)
            {
                return ValueTask.FromException<ChannelMapping?>(Error);
            }

            return _completion is null
                ? ValueTask.FromResult(Result)
                : new(_completion.Task.WaitAsync(cancellationToken));
        }

        public void Block(ChannelMapping? result)
        {
            Result = result;
            _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public void Complete() => _completion!.TrySetResult(Result);
    }

    private sealed class FakeLightingBackend : ILightingBackend
    {
        public int AcquireCount { get; private set; }
        public int ReleaseCount { get; private set; }
        public bool IsAcquired { get; private set; }
        public List<string> Events { get; } = [];
        public List<AppliedLighting> Applied { get; } = [];

        public ValueTask AcquireAsync(CancellationToken cancellationToken)
        {
            AcquireCount++;
            IsAcquired = true;
            return ValueTask.CompletedTask;
        }

        public ValueTask<IReadOnlyList<LightingDevice>> EnumerateAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<LightingDevice>>([]);

        public ValueTask ApplyAsync(
            LightingFrame frame,
            ChannelMapping mapping,
            CancellationToken cancellationToken)
        {
            Assert.True(IsAcquired);
            Events.Add("apply");
            Applied.Add(new(frame, mapping));
            return ValueTask.CompletedTask;
        }

        public ValueTask IdentifyAsync(CancellationToken cancellationToken)
        {
            Assert.True(IsAcquired);
            Events.Add("identify");
            return ValueTask.CompletedTask;
        }

        public ValueTask ReleaseAsync(CancellationToken cancellationToken)
        {
            ReleaseCount++;
            IsAcquired = false;
            return ValueTask.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed record AppliedLighting(LightingFrame Frame, ChannelMapping Mapping);

    private sealed class EmptyProcessSource : IProcessSnapshotSource
    {
        public IReadOnlyList<string> GetProcessNames() => [];
    }

    private sealed class FakeTelemetrySource : IHardwareTelemetrySource
    {
        public ValueTask<RawTelemetry> ReadAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(new RawTelemetry(70, 60, 25, 75));

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class SilentNotifier : IRuntimeNotifier
    {
        public void Notify(string key, string message)
        {
        }
    }

    private sealed class SilentLogger : ISanitizedAppLogger
    {
        public void LogError(string eventName, string errorType)
        {
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
