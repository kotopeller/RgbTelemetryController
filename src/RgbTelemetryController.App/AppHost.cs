using System.Runtime.ExceptionServices;
using RgbTelemetryController.App.Configuration;
using RgbTelemetryController.App.Infrastructure;
using RgbTelemetryController.App.Lighting;
using RgbTelemetryController.App.Lighting.Usb;
using RgbTelemetryController.App.Lighting.Vga;
using RgbTelemetryController.App.Runtime;
using RgbTelemetryController.App.Sensors;
using RgbTelemetryController.App.Tray;
using RgbTelemetryController.Core.Abstractions;
using RgbTelemetryController.Core.Configuration;
using RgbTelemetryController.Core.Telemetry;

namespace RgbTelemetryController.App;

internal interface IAppHostDependencies
{
    IControllerConfigStore ConfigStore { get; }

    IHardwareTelemetrySource TelemetrySource { get; }

    ILightingBackend LightingBackend { get; }

    IProcessSnapshotSource ProcessSnapshotSource { get; }

    IRuntimeNotifier Notifier { get; }

    ISanitizedAppLogger Logger { get; }

    TimeProvider TimeProvider { get; }
}

internal interface IAppTrayLifetime
{
    Task StopAsync();
}

public sealed class AppHost : IAsyncDisposable
{
    private readonly IHardwareTelemetrySource _telemetrySource;
    private readonly ILightingBackend _lightingBackend;
    private readonly ISanitizedAppLogger _logger;
    private readonly object _disposeGate = new();
    private IAppTrayLifetime? _trayLifetime;
    private TrayApplicationContext? _trayContext;
    private Task? _disposeTask;

    private AppHost(
        ControllerLoop controller,
        IHardwareTelemetrySource telemetrySource,
        ILightingBackend lightingBackend,
        ISanitizedAppLogger logger)
    {
        Controller = controller;
        _telemetrySource = telemetrySource;
        _lightingBackend = lightingBackend;
        _logger = logger;
    }

    public ControllerLoop Controller { get; }

    public TrayApplicationContext TrayContext =>
        _trayContext ?? throw new InvalidOperationException("The production tray is not attached.");

    public void Start() => TrayContext.ScheduleStart();

    public static AppHost CreateProduction()
    {
        var uiContext = SynchronizationContext.Current;
        if (uiContext is not WindowsFormsSynchronizationContext)
        {
            throw new InvalidOperationException(
                "Production composition requires the WinForms synchronization context on the main UI thread.");
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            throw new InvalidOperationException("The local application data directory is unavailable.");
        }

        var applicationDirectory = Path.Combine(localAppData, "RgbTelemetryController");
        var logDirectory = Path.Combine(applicationDirectory, "logs");
        var logFilePath = Path.Combine(logDirectory, "controller.log");
        var timeProvider = TimeProvider.System;
        var configStore = new JsonConfigStore(applicationDirectory, timeProvider);
        var logger = new RollingFileLog(logDirectory, timeProvider);
        IHardwareTelemetrySource? telemetrySource = null;
        ILightingBackend? lightingBackend = null;
        AppHost? host = null;

        try
        {
            var config = LoadConfigurationForBootstrap(configStore);
            telemetrySource = new LibreHardwareTelemetrySource();
            lightingBackend = new DirectLightingBackend(HidAuraUsbTransport.Open, VgaExtraGpuZone.TryOpen);
            var notifier = new WinFormsRuntimeNotifier(uiContext);
            var dependencies = new ProductionDependencies(
                configStore,
                telemetrySource,
                lightingBackend,
                new ProcessSnapshotSource(),
                notifier,
                logger,
                timeProvider);
            host = Create(dependencies, config);
            var commands = new TrayCommandModel(
                host.Controller,
                new ChannelMappingDialogService(),
                config);
            var tray = new TrayApplicationContext(
                commands,
                host.Controller,
                notifier,
                logger,
                new ExplorerLogFileLauncher(),
                logFilePath,
                host);
            host.AttachTray(tray);
            notifier.Attach(tray);
            return host;
        }
        catch (Exception exception)
        {
            LogBootstrapFailure(logger, exception);
            CleanupFailedBootstrap(host, telemetrySource, lightingBackend, logger);
            ExceptionDispatchInfo.Capture(exception).Throw();
            throw;
        }
    }

    internal static AppHost CreateForTesting(IAppHostDependencies dependencies)
    {
        ArgumentNullException.ThrowIfNull(dependencies);
        try
        {
            var config = LoadConfigurationForBootstrap(dependencies.ConfigStore);
            return Create(dependencies, config);
        }
        catch (Exception exception)
        {
            LogBootstrapFailure(dependencies.Logger, exception);
            CleanupFailedBootstrap(
                host: null,
                dependencies.TelemetrySource,
                dependencies.LightingBackend,
                dependencies.Logger);
            ExceptionDispatchInfo.Capture(exception).Throw();
            throw;
        }
    }

    private static ControllerConfig LoadConfigurationForBootstrap(
        IControllerConfigStore configStore)
    {
        var currentContext = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(null);
            return configStore.LoadOrCreateAsync(CancellationToken.None)
                .GetAwaiter()
                .GetResult();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(currentContext);
        }
    }

    private static void LogBootstrapFailure(
        ISanitizedAppLogger logger,
        Exception exception)
    {
        try
        {
            logger.LogError("application-bootstrap", exception.GetType().Name);
        }
        catch
        {
        }
    }

    private static void CleanupFailedBootstrap(
        AppHost? host,
        IHardwareTelemetrySource? telemetrySource,
        ILightingBackend? lightingBackend,
        ISanitizedAppLogger logger)
    {
        if (host is not null)
        {
            DisposeBestEffort(host.DisposeAsync);
            return;
        }

        if (telemetrySource is not null)
        {
            DisposeBestEffort(telemetrySource.DisposeAsync);
        }

        if (lightingBackend is not null)
        {
            DisposeBestEffort(lightingBackend.DisposeAsync);
        }

        try
        {
            (logger as IDisposable)?.Dispose();
        }
        catch
        {
        }
    }

    private static void DisposeBestEffort(Func<ValueTask> dispose)
    {
        try
        {
            dispose().AsTask().GetAwaiter().GetResult();
        }
        catch
        {
        }
    }

    private static AppHost Create(
        IAppHostDependencies dependencies,
        ControllerConfig config)
    {
        var controller = new ControllerLoop(
            new ConflictDetector(dependencies.ProcessSnapshotSource),
            dependencies.TelemetrySource,
            dependencies.LightingBackend,
            config,
            TelemetryColorPolicy.Create(config),
            dependencies.Notifier,
            dependencies.Logger,
            dependencies.TimeProvider,
            dependencies.ConfigStore);

        return new AppHost(
            controller,
            dependencies.TelemetrySource,
            dependencies.LightingBackend,
            dependencies.Logger);
    }

    internal void AttachTrayForTesting(IAppTrayLifetime trayLifetime) =>
        AttachTray(trayLifetime);

    public ValueTask DisposeAsync()
    {
        lock (_disposeGate)
        {
            _disposeTask ??= DisposeCoreAsync();
            return new ValueTask(_disposeTask);
        }
    }

    private async Task DisposeCoreAsync()
    {
        Exception? failure = null;
        if (_trayLifetime is not null)
        {
            failure = await CaptureFailureAsync(
                    () => new ValueTask(_trayLifetime.StopAsync()),
                    failure)
                .ConfigureAwait(false);
        }

        failure = await CaptureFailureAsync(Controller.ShutdownAsync, failure).ConfigureAwait(false);
        failure = await CaptureFailureAsync(_telemetrySource.DisposeAsync, failure).ConfigureAwait(false);
        failure = await CaptureFailureAsync(_lightingBackend.DisposeAsync, failure).ConfigureAwait(false);

        try
        {
            (_logger as IDisposable)?.Dispose();
        }
        catch (Exception exception)
        {
            failure ??= exception;
        }

        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private static async Task<Exception?> CaptureFailureAsync(
        Func<ValueTask> dispose,
        Exception? failure)
    {
        try
        {
            await dispose().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            failure ??= exception;
        }

        return failure;
    }

    private void AttachTray(IAppTrayLifetime trayLifetime)
    {
        ArgumentNullException.ThrowIfNull(trayLifetime);
        lock (_disposeGate)
        {
            ObjectDisposedException.ThrowIf(_disposeTask is not null, this);
            if (_trayLifetime is not null)
            {
                throw new InvalidOperationException("A tray lifetime is already attached.");
            }

            _trayLifetime = trayLifetime;
            _trayContext = trayLifetime as TrayApplicationContext;
        }
    }

    private sealed record ProductionDependencies(
        IControllerConfigStore ConfigStore,
        IHardwareTelemetrySource TelemetrySource,
        ILightingBackend LightingBackend,
        IProcessSnapshotSource ProcessSnapshotSource,
        IRuntimeNotifier Notifier,
        ISanitizedAppLogger Logger,
        TimeProvider TimeProvider) : IAppHostDependencies;
}
