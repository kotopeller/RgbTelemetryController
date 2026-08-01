using System.Windows.Forms;
using RgbTelemetryController.App.Configuration;
using RgbTelemetryController.App.Runtime;
using RgbTelemetryController.App.Tray;
using RgbTelemetryController.Core.Abstractions;
using RgbTelemetryController.Core.Color;
using RgbTelemetryController.Core.Configuration;
using RgbTelemetryController.Core.Lighting;
using RgbTelemetryController.Core.Telemetry;

namespace RgbTelemetryController.App.Tests.Composition;

public sealed class AppHostTests
{
    private static readonly DateTimeOffset FixedNow =
        DateTimeOffset.Parse("2026-08-01T12:00:00Z");

    [Fact]
    public async Task Testing_composition_runs_one_iteration_without_external_boundaries()
    {
        var dependencies = TestDependencies.AllFake();
        await using var host = AppHost.CreateForTesting(dependencies);

        await host.Controller.RunIterationAsync(FixedNow, CancellationToken.None);

        Assert.Equal(1, dependencies.ConfigStore.LoadCount);
        Assert.Equal(1, dependencies.Processes.SnapshotCount);
        Assert.Equal(1, dependencies.Telemetry.ReadCount);
        Assert.Equal(1, dependencies.Lighting.ApplyCount);
        Assert.Equal(new RgbColor(12, 34, 56), dependencies.Lighting.LastFrame!.Front);
        Assert.Equal(new RgbColor(65, 43, 21), dependencies.Lighting.LastFrame.WaterBlock);
        Assert.Equal(new RgbColor(65, 43, 21), dependencies.Lighting.LastFrame.Gpu);
        Assert.Equal(0, dependencies.ConfigStore.FileSystemAccessCount);
        Assert.Equal(0, dependencies.Processes.RealProcessTableAccessCount);
        Assert.Equal(0, dependencies.Telemetry.NvmlAccessCount);
        Assert.Equal(0, dependencies.Lighting.ComAccessCount);
    }

    [Fact]
    public async Task Configuration_bootstrap_does_not_capture_a_non_pumping_WinForms_context()
    {
        var dependencies = YieldingDependencies.AllFake();

        await RunOnStaThreadAsync(() =>
        {
            var uiContext = new WindowsFormsSynchronizationContext();
            SynchronizationContext.SetSynchronizationContext(uiContext);
            var host = AppHost.CreateForTesting(dependencies);
            Assert.Same(uiContext, SynchronizationContext.Current);
            host.DisposeAsync().AsTask().GetAwaiter().GetResult();
        });

        Assert.Null(dependencies.ConfigStore.LoadContinuationContext);
    }

    [Fact]
    public void Bootstrap_failure_is_logged_and_disposes_each_owned_resource_once()
    {
        var failure = new InvalidOperationException("sensitive bootstrap detail");
        var dependencies = FailingDependencies.AllFake(failure);

        var thrown = Assert.Throws<InvalidOperationException>(
            () => AppHost.CreateForTesting(dependencies));

        Assert.Same(failure, thrown);
        Assert.Equal(
            [("application-bootstrap", nameof(InvalidOperationException))],
            dependencies.Logger.Entries);
        Assert.Equal(1, dependencies.Telemetry.DisposeCount);
        Assert.Equal(1, dependencies.Lighting.DisposeCount);
        Assert.Equal(1, dependencies.Logger.DisposeCount);
        Assert.DoesNotContain("sensitive bootstrap detail", dependencies.Logger.Entries[0].ErrorType);
    }

    [Fact]
    public async Task Concurrent_host_disposal_releases_each_owned_resource_once()
    {
        var dependencies = TestDependencies.AllFake();
        var host = AppHost.CreateForTesting(dependencies);
        var trayLifetime = new RecordingTrayLifetime();
        host.AttachTrayForTesting(trayLifetime);
        await host.Controller.RunIterationAsync(FixedNow, CancellationToken.None);

        await Task.WhenAll(
            host.DisposeAsync().AsTask(),
            host.DisposeAsync().AsTask());

        Assert.Equal(1, dependencies.Lighting.ReleaseCount);
        Assert.Equal(1, dependencies.Telemetry.DisposeCount);
        Assert.Equal(1, dependencies.Lighting.DisposeCount);
        Assert.Equal(1, dependencies.Logger.DisposeCount);
        Assert.Equal(1, trayLifetime.StopCount);
    }

    [Fact]
    public async Task Tray_context_can_be_disposed_twice_without_repeating_cleanup()
    {
        await RunOnStaThreadAsync(() =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new WindowsFormsSynchronizationContext());
            var dependencies = TestDependencies.AllFake();
            var host = AppHost.CreateForTesting(dependencies);
            var commands = new TrayCommandModel(
                host.Controller,
                dependencies.ConfigStore,
                new CancelingMappingDialog(),
                dependencies.ConfigStore.Current);
            var tray = new TrayApplicationContext(
                commands,
                host.Controller,
                dependencies.Notifier,
                dependencies.Logger,
                new NoOpLogLauncher(),
                "controller.log",
                host);

            host.AttachTrayForTesting(tray);
            host.DisposeAsync().AsTask().GetAwaiter().GetResult();
            tray.Dispose();
            tray.Dispose();

            Assert.Equal(1, dependencies.Telemetry.DisposeCount);
            Assert.Equal(1, dependencies.Lighting.DisposeCount);
            Assert.Equal(1, dependencies.Logger.DisposeCount);
        });
    }

    [Fact]
    public async Task First_run_mapping_cancel_still_starts_all_off_output()
    {
        await RunOnStaThreadAsync(() =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new WindowsFormsSynchronizationContext());
            var dependencies = TestDependencies.AllFake();
            dependencies.ConfigStore.SaveAsync(
                dependencies.ConfigStore.Current with
                {
                    LastMode = OperatingMode.AllOff,
                    Channels = null
                },
                CancellationToken.None).GetAwaiter().GetResult();
            var host = AppHost.CreateForTesting(dependencies);
            var commands = new TrayCommandModel(
                host.Controller,
                dependencies.ConfigStore,
                new CancelingMappingDialog(),
                dependencies.ConfigStore.Current);
            var tray = new TrayApplicationContext(
                commands,
                host.Controller,
                dependencies.Notifier,
                dependencies.Logger,
                new NoOpLogLauncher(),
                "controller.log",
                host);
            host.AttachTrayForTesting(tray);

            tray.StartAsync().GetAwaiter().GetResult();

            Assert.True(dependencies.Lighting.BlackoutCount >= 1);
            Assert.Null(commands.Config.Channels);
            Assert.Empty(dependencies.Lighting.AppliedMappings);
            host.DisposeAsync().AsTask().GetAwaiter().GetResult();
        });
    }

    [Fact]
    public async Task First_run_mapping_cancel_still_starts_unconfigured_monitoring()
    {
        await RunOnStaThreadAsync(() =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new WindowsFormsSynchronizationContext());
            var dependencies = TestDependencies.AllFake();
            dependencies.ConfigStore.SaveAsync(
                dependencies.ConfigStore.Current with { Channels = null },
                CancellationToken.None).GetAwaiter().GetResult();
            var host = AppHost.CreateForTesting(dependencies);
            var commands = new TrayCommandModel(
                host.Controller,
                dependencies.ConfigStore,
                new CancelingMappingDialog(),
                dependencies.ConfigStore.Current);
            var tray = new TrayApplicationContext(
                commands,
                host.Controller,
                dependencies.Notifier,
                dependencies.Logger,
                new NoOpLogLauncher(),
                "controller.log",
                host);
            host.AttachTrayForTesting(tray);

            tray.StartAsync().GetAwaiter().GetResult();

            Assert.True(dependencies.Telemetry.ReadCount >= 1);
            Assert.Null(commands.Config.Channels);
            Assert.Equal(0, dependencies.Lighting.ApplyCount);
            Assert.Equal(0, dependencies.Lighting.BlackoutCount);
            host.DisposeAsync().AsTask().GetAwaiter().GetResult();
        });
    }

    private sealed record TestDependencies(
        InMemoryConfigStore ConfigStore,
        FixedTelemetrySource Telemetry,
        FakeLightingBackend Lighting,
        EmptyProcessSnapshotSource Processes,
        CollectingNotifier Notifier,
        CollectingLogger Logger,
        TimeProvider TimeProvider) : IAppHostDependencies
    {
        IControllerConfigStore IAppHostDependencies.ConfigStore => ConfigStore;

        IHardwareTelemetrySource IAppHostDependencies.TelemetrySource => Telemetry;

        ILightingBackend IAppHostDependencies.LightingBackend => Lighting;

        IProcessSnapshotSource IAppHostDependencies.ProcessSnapshotSource => Processes;

        IRuntimeNotifier IAppHostDependencies.Notifier => Notifier;

        ISanitizedAppLogger IAppHostDependencies.Logger => Logger;

        public static TestDependencies AllFake()
        {
            var config = ControllerConfig.CreateDefault() with
            {
                Channels = new ChannelMapping(
                    ArgbChannel.Strip1,
                    ArgbChannel.Strip2,
                    ArgbChannel.Strip3),
                TemperatureGradient =
                [
                    new(0, new RgbColor(12, 34, 56)),
                    new(100, new RgbColor(12, 34, 56))
                ],
                LoadGradient =
                [
                    new(0, new RgbColor(65, 43, 21)),
                    new(100, new RgbColor(65, 43, 21))
                ]
            };

            return new(
                new InMemoryConfigStore(config),
                new FixedTelemetrySource(new RawTelemetry(70, 60, 25, 75)),
                new FakeLightingBackend(),
                new EmptyProcessSnapshotSource(),
                new CollectingNotifier(),
                new CollectingLogger(),
                new FixedTimeProvider(FixedNow));
        }
    }

    private sealed record YieldingDependencies(
        YieldingConfigStore ConfigStore,
        FixedTelemetrySource Telemetry,
        FakeLightingBackend Lighting,
        EmptyProcessSnapshotSource Processes,
        CollectingNotifier Notifier,
        CollectingLogger Logger,
        TimeProvider TimeProvider) : IAppHostDependencies
    {
        IControllerConfigStore IAppHostDependencies.ConfigStore => ConfigStore;

        IHardwareTelemetrySource IAppHostDependencies.TelemetrySource => Telemetry;

        ILightingBackend IAppHostDependencies.LightingBackend => Lighting;

        IProcessSnapshotSource IAppHostDependencies.ProcessSnapshotSource => Processes;

        IRuntimeNotifier IAppHostDependencies.Notifier => Notifier;

        ISanitizedAppLogger IAppHostDependencies.Logger => Logger;

        public static YieldingDependencies AllFake()
        {
            var config = ControllerConfig.CreateDefault() with
            {
                Channels = new ChannelMapping(
                    ArgbChannel.Strip1,
                    ArgbChannel.Strip2,
                    ArgbChannel.Strip3)
            };
            return new(
                new YieldingConfigStore(config),
                new FixedTelemetrySource(new RawTelemetry(70, 60, 25, 75)),
                new FakeLightingBackend(),
                new EmptyProcessSnapshotSource(),
                new CollectingNotifier(),
                new CollectingLogger(),
                new FixedTimeProvider(FixedNow));
        }
    }

    private sealed record FailingDependencies(
        FailingConfigStore ConfigStore,
        FixedTelemetrySource Telemetry,
        FakeLightingBackend Lighting,
        EmptyProcessSnapshotSource Processes,
        CollectingNotifier Notifier,
        CollectingLogger Logger,
        TimeProvider TimeProvider) : IAppHostDependencies
    {
        IControllerConfigStore IAppHostDependencies.ConfigStore => ConfigStore;

        IHardwareTelemetrySource IAppHostDependencies.TelemetrySource => Telemetry;

        ILightingBackend IAppHostDependencies.LightingBackend => Lighting;

        IProcessSnapshotSource IAppHostDependencies.ProcessSnapshotSource => Processes;

        IRuntimeNotifier IAppHostDependencies.Notifier => Notifier;

        ISanitizedAppLogger IAppHostDependencies.Logger => Logger;

        public static FailingDependencies AllFake(Exception failure)
        {
            return new(
                new FailingConfigStore(failure),
                new FixedTelemetrySource(new RawTelemetry(70, 60, 25, 75)),
                new FakeLightingBackend(),
                new EmptyProcessSnapshotSource(),
                new CollectingNotifier(),
                new CollectingLogger(),
                new FixedTimeProvider(FixedNow));
        }
    }

    private sealed class InMemoryConfigStore(ControllerConfig config) : IControllerConfigStore
    {
        public ControllerConfig Current => config;

        public int LoadCount { get; private set; }

        public int FileSystemAccessCount => 0;

        public Task<ControllerConfig> LoadOrCreateAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LoadCount++;
            return Task.FromResult(config);
        }

        public Task SaveAsync(ControllerConfig updated, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            config = updated;
            return Task.CompletedTask;
        }
    }

    private sealed class YieldingConfigStore(ControllerConfig config) : IControllerConfigStore
    {
        public SynchronizationContext? LoadContinuationContext { get; private set; }

        public async Task<ControllerConfig> LoadOrCreateAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            LoadContinuationContext = SynchronizationContext.Current;
            return config;
        }

        public Task SaveAsync(ControllerConfig updated, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class FailingConfigStore(Exception failure) : IControllerConfigStore
    {
        public Task<ControllerConfig> LoadOrCreateAsync(CancellationToken cancellationToken) =>
            Task.FromException<ControllerConfig>(failure);

        public Task SaveAsync(ControllerConfig config, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class FixedTelemetrySource(RawTelemetry telemetry) : IHardwareTelemetrySource
    {
        public int ReadCount { get; private set; }

        public int DisposeCount { get; private set; }

        public int NvmlAccessCount => 0;

        public ValueTask<RawTelemetry> ReadAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadCount++;
            return ValueTask.FromResult(telemetry);
        }

        public ValueTask DisposeAsync()
        {
            DisposeCount++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeLightingBackend : ILightingBackend
    {
        private bool _acquired;

        public int ApplyCount { get; private set; }

        public int BlackoutCount { get; private set; }

        public List<ChannelMapping> AppliedMappings { get; } = [];

        public LightingFrame? LastFrame { get; private set; }

        public int ReleaseCount { get; private set; }

        public int DisposeCount { get; private set; }

        public int ComAccessCount => 0;

        public ValueTask AcquireAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _acquired = true;
            return ValueTask.CompletedTask;
        }

        public ValueTask<IReadOnlyList<LightingDevice>> EnumerateAsync(
            CancellationToken cancellationToken) =>
            ValueTask.FromResult<IReadOnlyList<LightingDevice>>([]);

        public ValueTask ApplyAsync(
            LightingFrame frame,
            ChannelMapping mapping,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.True(_acquired);
            ApplyCount++;
            LastFrame = frame;
            AppliedMappings.Add(mapping);
            return ValueTask.CompletedTask;
        }

        public ValueTask IdentifyAsync(CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;

        public ValueTask BlackoutAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.True(_acquired);
            BlackoutCount++;
            return ValueTask.CompletedTask;
        }

        public ValueTask ReleaseAsync(CancellationToken cancellationToken)
        {
            ReleaseCount++;
            _acquired = false;
            return ValueTask.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            DisposeCount++;
            return ValueTask.CompletedTask;
        }
    }

    private sealed class EmptyProcessSnapshotSource : IProcessSnapshotSource
    {
        public int SnapshotCount { get; private set; }

        public int RealProcessTableAccessCount => 0;

        public IReadOnlyList<string> GetProcessNames()
        {
            SnapshotCount++;
            return [];
        }
    }

    private sealed class CollectingNotifier : IRuntimeNotifier
    {
        public List<(string Key, string Message)> Notifications { get; } = [];

        public void Notify(string key, string message) => Notifications.Add((key, message));
    }

    private sealed class CollectingLogger : ISanitizedAppLogger, IDisposable
    {
        public List<(string EventName, string ErrorType)> Entries { get; } = [];

        public int DisposeCount { get; private set; }

        public void LogError(string eventName, string errorType) => Entries.Add((eventName, errorType));

        public void Dispose() => DisposeCount++;
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class CancelingMappingDialog : IChannelMappingDialog
    {
        public ValueTask<ChannelMapping?> ShowAsync(
            ChannelMapping? current,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult<ChannelMapping?>(null);
    }

    private sealed class NoOpLogLauncher : ILogFileLauncher
    {
        public void Select(string logFilePath)
        {
        }
    }

    private sealed class RecordingTrayLifetime : IAppTrayLifetime
    {
        public int StopCount { get; private set; }

        public Task StopAsync()
        {
            StopCount++;
            return Task.CompletedTask;
        }
    }

    private static Task RunOnStaThreadAsync(Action action)
    {
        var completion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                action();
                completion.TrySetResult();
            }
            catch (Exception exception)
            {
                completion.TrySetException(exception);
            }
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }
}
