using RgbTelemetryController.App.Configuration;
using RgbTelemetryController.App.Lighting;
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
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);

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
    public async Task Failed_mode_persistence_leaves_runtime_config_and_check_state_unchanged()
    {
        var fixture = TrayFixture.Create();
        fixture.Store.NextSaveError = new IOException("save failed");

        await Assert.ThrowsAsync<IOException>(() =>
            fixture.Commands.SelectModeAsync(OperatingMode.AllOff, CancellationToken.None));

        Assert.Equal(OperatingMode.Dynamic, fixture.Config.LastMode);
        Assert.Equal(OperatingMode.Dynamic, fixture.Store.Current.LastMode);
        Assert.True(fixture.IsChecked(OperatingMode.Dynamic));
        Assert.False(fixture.IsChecked(OperatingMode.AllOff));
    }

    [Fact]
    public async Task Overlapping_mode_then_mapping_commands_preserve_both_mutations()
    {
        var fixture = TrayFixture.Create();
        var mapping = new ChannelMapping(ArgbChannel.Strip2, ArgbChannel.Strip3, ArgbChannel.Strip1);
        fixture.Dialog.Result = mapping;
        fixture.Store.BlockNextSave();

        var modeCommand = fixture.Commands.SelectModeAsync(
            OperatingMode.InteriorOnly,
            CancellationToken.None);
        await fixture.Store.SaveStarted;
        var mappingCommand = fixture.Commands.IdentifyChannelsAsync(CancellationToken.None);

        await Task.Yield();
        Assert.False(fixture.Dialog.ShowStarted.IsCompleted);
        fixture.Store.ReleaseSave();
        await Task.WhenAll(modeCommand, mappingCommand);

        Assert.Equal(OperatingMode.InteriorOnly, fixture.Config.LastMode);
        Assert.Equal(mapping, fixture.Config.Channels);
        Assert.Equal(fixture.Config, fixture.Store.Current);
        Assert.Equal(1, fixture.Store.MaximumConcurrentSaves);
    }

    [Fact]
    public async Task Overlapping_mode_commands_finish_in_serialized_order()
    {
        var fixture = TrayFixture.Create();
        fixture.Store.BlockNextSave();

        var first = fixture.Commands.SelectModeAsync(
            OperatingMode.InteriorOnly,
            CancellationToken.None);
        await fixture.Store.SaveStarted;
        var second = fixture.Commands.SelectModeAsync(
            OperatingMode.AllOff,
            CancellationToken.None);

        fixture.Store.ReleaseSave();
        await Task.WhenAll(first, second);

        Assert.Equal(OperatingMode.AllOff, fixture.Config.LastMode);
        Assert.Equal(OperatingMode.AllOff, fixture.Store.Current.LastMode);
        Assert.True(fixture.IsChecked(OperatingMode.AllOff));
        Assert.Equal(1, fixture.Store.MaximumConcurrentSaves);
    }

    [Fact]
    public async Task Stale_mode_save_cannot_resurrect_mapping_invalidated_by_a_concurrent_mismatch()
    {
        var fixture = TrayFixture.Create();
        fixture.Lighting.NextApplyMismatch = new AuraDeviceMismatchException(
            ["AddressableStrip 3"],
            ["AddressableStrip 1", "AddressableStrip 2", "AddressableStrip 3"],
            ["AddressableStrip 1", "AddressableStrip 2", "AddressableStrip Renamed"]);
        fixture.Store.BlockNextSave();

        var modeSave = fixture.Commands.SelectModeAsync(
            OperatingMode.InteriorOnly,
            CancellationToken.None);
        try
        {
            await fixture.Store.SaveStarted.WaitAsync(TestTimeout);

            var mismatchInvalidation = fixture.Controller
                .RunIterationAsync(fixture.Now, CancellationToken.None)
                .AsTask();

            Assert.False(mismatchInvalidation.IsCompleted);

            fixture.Store.ReleaseSave();
            await Task.WhenAll(modeSave, mismatchInvalidation).WaitAsync(TestTimeout);

            Assert.Null(fixture.Controller.GetConfigSnapshot().Channels);
            Assert.Null(fixture.Store.Current.Channels);
            Assert.False(fixture.Lighting.IsAcquired);
            var restartConfig = await fixture.Store.LoadOrCreateAsync(CancellationToken.None)
                .WaitAsync(TestTimeout);
            Assert.Null(restartConfig.Channels);

            await fixture.Controller.RunIterationAsync(
                fixture.Now.AddSeconds(1),
                CancellationToken.None).AsTask().WaitAsync(TestTimeout);
            Assert.Equal(1, fixture.Lighting.AcquireCount);
            Assert.Equal(1, fixture.Lighting.ApplyAttempts);
            Assert.False(fixture.Controller.GetStateSnapshot().IsLightingAcquired);
        }
        finally
        {
            fixture.Store.ReleaseSave();
            try
            {
                await modeSave.WaitAsync(TestTimeout);
            }
            catch
            {
            }
        }
    }

    [Fact]
    public async Task Identification_pauses_normal_output_while_periodic_conflict_scans_remain_live()
    {
        var fixture = TrayFixture.Create();
        var savedMapping = new ChannelMapping(ArgbChannel.Strip2, ArgbChannel.Strip3, ArgbChannel.Strip1);
        fixture.Dialog.Block(savedMapping);
        using var cancellation = new CancellationTokenSource();

        var identification = fixture.Commands.IdentifyChannelsAsync(cancellation.Token);
        try
        {
            await fixture.Dialog.ShowStarted.WaitAsync(TestTimeout);

            await fixture.Controller.RunIterationAsync(fixture.Now, CancellationToken.None)
                .AsTask().WaitAsync(TestTimeout);
            Assert.Equal(["identify"], fixture.Lighting.Events);
            Assert.Empty(fixture.Lighting.Applied);

            fixture.Processes.Set("iCUE");
            await fixture.Controller.RunIterationAsync(fixture.Now.AddSeconds(1), CancellationToken.None)
                .AsTask().WaitAsync(TestTimeout);

            Assert.False(await identification.WaitAsync(TestTimeout));
            Assert.True(fixture.Dialog.CancellationObserved);
            Assert.Empty(fixture.Store.Saved);
            Assert.Equal(1, fixture.Lighting.ReleaseCount);
            Assert.False(fixture.Lighting.IsAcquired);
            Assert.True(fixture.Controller.GetStateSnapshot().IsSuspended);
        }
        finally
        {
            cancellation.Cancel();
            fixture.Dialog.Complete();
            try
            {
                await identification.WaitAsync(TestTimeout);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    [Fact]
    public async Task Cancel_restores_the_active_mode_without_persisting_mapping()
    {
        var fixture = TrayFixture.Create(mode: OperatingMode.AllOff);
        fixture.Dialog.Result = null;

        Assert.False(await fixture.Commands.IdentifyChannelsAsync(CancellationToken.None));

        Assert.Empty(fixture.Store.Saved);
        Assert.Empty(fixture.Lighting.Applied);
        Assert.Equal(1, fixture.Lighting.BlackoutCount);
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
            FakeDialog dialog,
            FakeProcessSource processes)
        {
            Controller = controller;
            Commands = commands;
            Store = store;
            Lighting = lighting;
            Dialog = dialog;
            Processes = processes;
        }

        public ControllerLoop Controller { get; }
        public TrayCommandModel Commands { get; }
        public InMemoryConfigStore Store { get; }
        public FakeLightingBackend Lighting { get; }
        public FakeDialog Dialog { get; }
        public FakeProcessSource Processes { get; }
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
            var processes = new FakeProcessSource();
            var store = new InMemoryConfigStore(config);
            var controller = new ControllerLoop(
                new ConflictDetector(processes),
                new FakeTelemetrySource(),
                lighting,
                config,
                TelemetryColorPolicy.CreateDefault(),
                new SilentNotifier(),
                new SilentLogger(),
                new FixedTimeProvider(FixedNow),
                store);
            var dialog = new FakeDialog { Result = config.Channels };
            var commands = new TrayCommandModel(controller, dialog, config);
            return new(controller, commands, store, lighting, dialog, processes);
        }

        public Task ClickModeAsync(OperatingMode mode) =>
            Commands.SelectModeAsync(mode, CancellationToken.None);

        public bool IsChecked(OperatingMode mode) => Commands.IsModeChecked(mode);
    }

    private sealed class InMemoryConfigStore : IControllerConfigStore
    {
        private readonly object _gate = new();
        private readonly List<ControllerConfig> _saved = [];
        private ControllerConfig _current;
        private TaskCompletionSource? _saveStarted;
        private TaskCompletionSource? _releaseSave;
        private bool _blockClaimed;
        private int _concurrentSaves;

        public InMemoryConfigStore(ControllerConfig initial)
        {
            _current = initial;
        }

        public ControllerConfig Current
        {
            get
            {
                lock (_gate)
                {
                    return _current;
                }
            }
        }

        public IReadOnlyList<ControllerConfig> Saved
        {
            get
            {
                lock (_gate)
                {
                    return _saved.ToArray();
                }
            }
        }

        public Exception? NextSaveError { get; set; }
        public int MaximumConcurrentSaves { get; private set; }
        public Task SaveStarted => _saveStarted?.Task ?? Task.CompletedTask;

        public Task<ControllerConfig> LoadOrCreateAsync(CancellationToken cancellationToken) =>
            Task.FromResult(Current);

        public async Task SaveAsync(ControllerConfig config, CancellationToken cancellationToken)
        {
            var concurrent = Interlocked.Increment(ref _concurrentSaves);
            MaximumConcurrentSaves = Math.Max(MaximumConcurrentSaves, concurrent);
            try
            {
                if (NextSaveError is { } error)
                {
                    NextSaveError = null;
                    throw error;
                }

                Task? release = null;
                lock (_gate)
                {
                    if (_releaseSave is not null && !_blockClaimed)
                    {
                        _blockClaimed = true;
                        _saveStarted!.TrySetResult();
                        release = _releaseSave.Task;
                    }
                }

                if (release is not null)
                {
                    await release.WaitAsync(cancellationToken);
                }

                lock (_gate)
                {
                    _current = config;
                    _saved.Add(config);
                }
            }
            finally
            {
                Interlocked.Decrement(ref _concurrentSaves);
            }
        }

        public void BlockNextSave()
        {
            _saveStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _releaseSave = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _blockClaimed = false;
        }

        public void ReleaseSave() => _releaseSave?.TrySetResult();
    }

    private sealed class FakeDialog : IChannelMappingDialog
    {
        private TaskCompletionSource<ChannelMapping?>? _completion;
        private readonly TaskCompletionSource _showStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ChannelMapping? Result { get; set; }
        public Exception? Error { get; set; }
        public Task ShowStarted => _showStarted.Task;
        public bool CancellationObserved => Volatile.Read(ref _cancellationObserved) != 0;
        private int _cancellationObserved;

        public ValueTask<ChannelMapping?> ShowAsync(
            ChannelMapping? current,
            CancellationToken cancellationToken)
        {
            _showStarted.TrySetResult();
            _ = cancellationToken.Register(
                () => Interlocked.Exchange(ref _cancellationObserved, 1));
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
        public int BlackoutCount { get; private set; }
        public int ApplyAttempts { get; private set; }
        public AuraDeviceMismatchException? NextApplyMismatch { get; set; }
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
            ApplyAttempts++;
            if (NextApplyMismatch is { } mismatch)
            {
                NextApplyMismatch = null;
                throw mismatch;
            }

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

        public ValueTask BlackoutAsync(CancellationToken cancellationToken)
        {
            Assert.True(IsAcquired);
            BlackoutCount++;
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

    public sealed class FakeProcessSource : IProcessSnapshotSource
    {
        private string[] _names = [];

        public IReadOnlyList<string> GetProcessNames() => _names;

        public void Set(params string[] names) => _names = names;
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
