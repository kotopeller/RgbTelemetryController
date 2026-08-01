using RgbTelemetryController.App.Configuration;
using RgbTelemetryController.App.Lighting;
using RgbTelemetryController.Core.Abstractions;
using RgbTelemetryController.Core.Configuration;
using RgbTelemetryController.Core.Lighting;
using RgbTelemetryController.Core.Telemetry;

namespace RgbTelemetryController.App.Runtime;

public interface IRuntimeNotifier
{
    void Notify(string key, string message);
}

public interface ISanitizedAppLogger
{
    void LogError(string eventName, string errorType);
}

public sealed record ControllerRuntimeState(
    OperatingMode Mode,
    double? CpuPackageC,
    double? GpuCoreC,
    double? CpuLoadPercent,
    double? GpuLoadPercent,
    bool IsSuspended,
    string? Conflict,
    bool IsLightingAcquired);

public sealed class ControllerLoop
{
    private readonly ConflictDetector _conflictDetector;
    private readonly IHardwareTelemetrySource _telemetrySource;
    private readonly ILightingBackend _lightingBackend;
    private ControllerConfig _config;
    private readonly TelemetryColorPolicy _colorPolicy;
    private readonly IRuntimeNotifier _notifier;
    private readonly ISanitizedAppLogger _logger;
    private readonly TimeProvider _timeProvider;
    private readonly IControllerConfigStore _configStore;
    private readonly MetricTracker _cpuPackageTracker;
    private readonly MetricTracker _gpuCoreTracker;
    private readonly MetricTracker _cpuLoadTracker;
    private readonly MetricTracker _gpuLoadTracker;
    private readonly double _criticalTemperatureC;
    private readonly double _criticalLoadPercent;
    private readonly SemaphoreSlim _iterationGate = new(1, 1);
    private readonly SemaphoreSlim _identificationGate = new(1, 1);
    private readonly object _stateGate = new();
    private readonly HashSet<string> _missingMetrics = new(StringComparer.Ordinal);
    private ControllerRuntimeState _state;
    private bool _lightingAcquired;
    private string? _activeConflict;
    private bool _identificationActive;
    private CancellationTokenSource? _activeIdentificationCancellation;
    private bool _auraMismatchNotified;

    public ControllerLoop(
        ConflictDetector conflictDetector,
        IHardwareTelemetrySource telemetrySource,
        ILightingBackend lightingBackend,
        ControllerConfig config,
        TelemetryColorPolicy colorPolicy,
        IRuntimeNotifier notifier,
        ISanitizedAppLogger logger,
        TimeProvider timeProvider,
        IControllerConfigStore configStore)
    {
        _conflictDetector = conflictDetector ?? throw new ArgumentNullException(nameof(conflictDetector));
        _telemetrySource = telemetrySource ?? throw new ArgumentNullException(nameof(telemetrySource));
        _lightingBackend = lightingBackend ?? throw new ArgumentNullException(nameof(lightingBackend));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _colorPolicy = colorPolicy ?? throw new ArgumentNullException(nameof(colorPolicy));
        _notifier = notifier ?? throw new ArgumentNullException(nameof(notifier));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _configStore = configStore ?? throw new ArgumentNullException(nameof(configStore));

        _config.Validate();
        _criticalTemperatureC = _config.TemperatureGradient[^1].Value;
        _criticalLoadPercent = _config.LoadGradient[^1].Value;
        var timeConstant = TimeSpan.FromSeconds(_config.SmoothingTimeConstantSeconds);
        var holdDuration = TimeSpan.FromSeconds(_config.SensorHoldSeconds);
        _cpuPackageTracker = CreateTemperatureTracker(timeConstant, holdDuration);
        _gpuCoreTracker = CreateTemperatureTracker(timeConstant, holdDuration);
        _cpuLoadTracker = CreateLoadTracker(timeConstant, holdDuration);
        _gpuLoadTracker = CreateLoadTracker(timeConstant, holdDuration);
        _state = new(_config.LastMode, null, null, null, null, false, null, false);
    }

    public ControllerRuntimeState GetStateSnapshot()
    {
        lock (_stateGate)
        {
            return _state;
        }
    }

    public ControllerConfig GetConfigSnapshot()
    {
        lock (_stateGate)
        {
            return _config;
        }
    }

    public async ValueTask SetModeAsync(OperatingMode mode, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        await _iterationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var updated = _config with { LastMode = mode };
            await PersistConfigAsync(updated, cancellationToken).ConfigureAwait(false);
            SetConfig(updated);
            UpdateState(state => state with { Mode = mode });
        }
        finally
        {
            _iterationGate.Release();
        }
    }

    public async ValueTask<bool> IdentifyChannelsAsync(
        Func<CancellationToken, ValueTask<ChannelMapping?>> showDialogAsync,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(showDialogAsync);

        await _identificationGate.WaitAsync(cancellationToken);
        using var conflictCancellation = new CancellationTokenSource();
        using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            conflictCancellation.Token);
        var lightingReady = false;
        try
        {
            await _iterationGate.WaitAsync(cancellationToken);
            try
            {
                if (!await RefreshConflictStateAsync(cancellationToken))
                {
                    return false;
                }

                lightingReady = await EnsureLightingAcquiredAsync(cancellationToken);
                if (!lightingReady)
                {
                    return false;
                }

                try
                {
                    await _lightingBackend.IdentifyAsync(linkedCancellation.Token);
                }
                catch (AuraDeviceMismatchException exception)
                {
                    await HandleAuraDeviceMismatchAsync(exception).ConfigureAwait(false);
                    return false;
                }
                catch
                {
                    await RestoreAfterIdentificationAsync().ConfigureAwait(false);
                    throw;
                }

                _activeIdentificationCancellation = conflictCancellation;
                _identificationActive = true;
            }
            finally
            {
                _iterationGate.Release();
            }

            ChannelMapping? mapping = null;
            var dialogCompleted = false;
            var canceledForConflict = false;
            var identificationSucceeded = false;
            try
            {
                try
                {
                    mapping = await showDialogAsync(linkedCancellation.Token);
                    dialogCompleted = true;
                }
                catch (OperationCanceledException) when (
                    conflictCancellation.IsCancellationRequested
                    && !cancellationToken.IsCancellationRequested)
                {
                    canceledForConflict = true;
                    dialogCompleted = true;
                }
            }
            finally
            {
                await _iterationGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                try
                {
                    var canInstallMapping = dialogCompleted
                        && !canceledForConflict
                        && !conflictCancellation.IsCancellationRequested
                        && _activeConflict is null
                        && mapping is not null;
                    try
                    {
                        if (canInstallMapping)
                        {
                            var updated = _config with { Channels = mapping };
                            await PersistConfigAsync(updated, cancellationToken).ConfigureAwait(false);
                            SetConfig(updated);
                            _auraMismatchNotified = false;
                            identificationSucceeded = true;
                        }
                    }
                    finally
                    {
                        if (ReferenceEquals(_activeIdentificationCancellation, conflictCancellation))
                        {
                            _activeIdentificationCancellation = null;
                            _identificationActive = false;
                        }

                        if (lightingReady)
                        {
                            await RestoreAfterIdentificationAsync().ConfigureAwait(false);
                        }
                    }
                }
                finally
                {
                    _iterationGate.Release();
                }
            }

            return identificationSucceeded;
        }
        finally
        {
            _identificationGate.Release();
        }
    }

    public ValueTask ShutdownAsync() => ReleaseForShutdownAsync();

    public async ValueTask RunIterationAsync(DateTimeOffset timestamp, CancellationToken cancellationToken)
    {
        await _iterationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await RunIterationCoreAsync(timestamp, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogError("controller-iteration", exception);
        }
        finally
        {
            _iterationGate.Release();
        }
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            await RunIterationAsync(_timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            using var timer = new PeriodicTimer(
                TimeSpan.FromSeconds(_config.SampleIntervalSeconds),
                _timeProvider);
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                await RunIterationAsync(_timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            await ReleaseForShutdownAsync().ConfigureAwait(false);
        }
    }

    private async ValueTask RunIterationCoreAsync(
        DateTimeOffset timestamp,
        CancellationToken cancellationToken)
    {
        if (!await RefreshConflictStateAsync(cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        if (_identificationActive)
        {
            return;
        }

        var mode = GetStateSnapshot().Mode;
        var requiresLighting = _config.Channels is not null || mode == OperatingMode.AllOff;
        if (requiresLighting && !await EnsureLightingAcquiredAsync(cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        RawTelemetry rawTelemetry;
        try
        {
            rawTelemetry = await _telemetrySource.ReadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogError("telemetry-read", exception);
            rawTelemetry = new(null, null, null, null);
        }

        var tracked = Track(rawTelemetry, timestamp);
        UpdateMissingNotifications(tracked);
        UpdateTelemetryState(tracked);

        if (!_lightingAcquired)
        {
            return;
        }

        if (mode == OperatingMode.AllOff)
        {
            try
            {
                await _lightingBackend.BlackoutAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                LogError("lighting-blackout", exception);
            }

            return;
        }

        if (_config.Channels is null)
        {
            return;
        }

        var colors = _colorPolicy.Map(tracked);
        var frame = LightingPolicy.Build(mode, colors, _config.MotherboardEnabled);
        try
        {
            await _lightingBackend.ApplyAsync(frame, _config.Channels, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (AuraDeviceMismatchException exception)
        {
            await HandleAuraDeviceMismatchAsync(exception).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            LogError("lighting-apply", exception);
        }
    }

    private async ValueTask SuspendForConflictAsync(string conflict, CancellationToken cancellationToken)
    {
        CancelActiveIdentification();

        if (!string.Equals(_activeConflict, conflict, StringComparison.OrdinalIgnoreCase))
        {
            _activeConflict = conflict;
            NotifyBestEffort(
                ConflictNotificationKey(conflict),
                $"RGB output paused while {conflict} is running.");
        }

        UpdateState(state => state with { IsSuspended = true, Conflict = conflict });
        if (!_lightingAcquired)
        {
            return;
        }

        await ReleaseLightingAsync(cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<bool> RefreshConflictStateAsync(CancellationToken cancellationToken)
    {
        string? conflict;
        try
        {
            conflict = _conflictDetector.GetConflict();
        }
        catch (Exception exception)
        {
            LogError("conflict-scan", exception);
            return false;
        }

        if (conflict is not null)
        {
            await SuspendForConflictAsync(conflict, cancellationToken).ConfigureAwait(false);
            return false;
        }

        _activeConflict = null;
        UpdateState(state => state with { IsSuspended = false, Conflict = null });
        return true;
    }

    private async ValueTask<bool> EnsureLightingAcquiredAsync(CancellationToken cancellationToken)
    {
        if (_lightingAcquired)
        {
            return true;
        }

        try
        {
            await _lightingBackend.AcquireAsync(cancellationToken).ConfigureAwait(false);
            SetLightingAcquired(true);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogError("lighting-acquire", exception);
            return false;
        }
    }

    private TrackedTelemetry Track(RawTelemetry raw, DateTimeOffset timestamp) => new(
        _cpuPackageTracker.Update(raw.CpuPackageC, timestamp, IsCritical(raw.CpuPackageC, _criticalTemperatureC)),
        _gpuCoreTracker.Update(raw.GpuCoreC, timestamp, IsCritical(raw.GpuCoreC, _criticalTemperatureC)),
        _cpuLoadTracker.Update(raw.CpuLoadPercent, timestamp, IsCritical(raw.CpuLoadPercent, _criticalLoadPercent)),
        _gpuLoadTracker.Update(raw.GpuLoadPercent, timestamp, IsCritical(raw.GpuLoadPercent, _criticalLoadPercent)));

    private void UpdateMissingNotifications(TrackedTelemetry tracked)
    {
        UpdateMissingNotification("cpu-package", "CPU package temperature", tracked.CpuPackage);
        UpdateMissingNotification("gpu-core", "GPU core temperature", tracked.GpuCore);
        UpdateMissingNotification("cpu-load", "CPU load", tracked.CpuLoad);
        UpdateMissingNotification("gpu-load", "GPU load", tracked.GpuLoad);
    }

    private void UpdateMissingNotification(string key, string displayName, TrackedMetric metric)
    {
        if (metric.Status == MetricStatus.Missing)
        {
            if (_missingMetrics.Add(key))
            {
                NotifyBestEffort($"sensor-missing:{key}", $"{displayName} sensor is missing.");
            }

            return;
        }

        _missingMetrics.Remove(key);
    }

    private void UpdateTelemetryState(TrackedTelemetry tracked)
    {
        UpdateState(state => state with
        {
            CpuPackageC = LatestValid(state.CpuPackageC, tracked.CpuPackage),
            GpuCoreC = LatestValid(state.GpuCoreC, tracked.GpuCore),
            CpuLoadPercent = LatestValid(state.CpuLoadPercent, tracked.CpuLoad),
            GpuLoadPercent = LatestValid(state.GpuLoadPercent, tracked.GpuLoad)
        });
    }

    private async ValueTask ReleaseForShutdownAsync()
    {
        await _iterationGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (!_lightingAcquired)
            {
                return;
            }

            await ReleaseLightingAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _iterationGate.Release();
        }
    }

    private async ValueTask RestoreAfterIdentificationAsync()
    {
        if (_config.Channels is null && GetStateSnapshot().Mode != OperatingMode.AllOff)
        {
            await ReleaseLightingAsync(CancellationToken.None).ConfigureAwait(false);
            return;
        }

        await RunIterationCoreAsync(_timeProvider.GetUtcNow(), CancellationToken.None).ConfigureAwait(false);
    }

    private void CancelActiveIdentification()
    {
        if (_activeIdentificationCancellation is null
            || _activeIdentificationCancellation.IsCancellationRequested)
        {
            return;
        }

        try
        {
            _activeIdentificationCancellation.Cancel();
        }
        catch (Exception exception)
        {
            LogError("identification-cancel", exception);
        }
    }

    private async ValueTask HandleAuraDeviceMismatchAsync(AuraDeviceMismatchException exception)
    {
        if (_lightingAcquired)
        {
            await ReleaseLightingAsync(CancellationToken.None).ConfigureAwait(false);
        }

        var invalidated = _config with { Channels = null };
        SetConfig(invalidated);
        try
        {
            await PersistConfigAsync(invalidated, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception saveException)
        {
            LogError("mapping-invalidation-save", saveException);
        }

        if (_auraMismatchNotified)
        {
            return;
        }

        _auraMismatchNotified = true;
        LogError("aura-device-mismatch", exception);
        NotifyBestEffort(
            "aura-device-mismatch",
            $"Aura device mapping is invalid. Allowed devices: {FormatDeviceNames(exception.AllowedDeviceNames)}. "
            + $"Current devices: {FormatDeviceNames(exception.CurrentDeviceNames)}. "
            + "Run Identify ARGB channels after checking the Aura devices.");
    }

    private Task PersistConfigAsync(ControllerConfig config, CancellationToken cancellationToken) =>
        _configStore.SaveAsync(config, cancellationToken);

    private async ValueTask ReleaseLightingAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _lightingBackend.ReleaseAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (
            cancellationToken.IsCancellationRequested &&
            exception.CancellationToken == cancellationToken)
        {
            throw;
        }
        catch (Exception exception)
        {
            LogError("lighting-release", exception);
        }

        SetLightingAcquired(false);
    }

    private void SetLightingAcquired(bool acquired)
    {
        _lightingAcquired = acquired;
        UpdateState(state => state with { IsLightingAcquired = acquired });
    }

    private void UpdateState(Func<ControllerRuntimeState, ControllerRuntimeState> update)
    {
        lock (_stateGate)
        {
            _state = update(_state);
        }
    }

    private void SetConfig(ControllerConfig config)
    {
        lock (_stateGate)
        {
            _config = config;
        }
    }

    private MetricTracker CreateTemperatureTracker(TimeSpan timeConstant, TimeSpan holdDuration) => new(
        timeConstant,
        holdDuration,
        _config.RecoverySampleCount,
        TelemetryMetricRanges.MinimumTemperatureC,
        TelemetryMetricRanges.MaximumTemperatureC);

    private MetricTracker CreateLoadTracker(TimeSpan timeConstant, TimeSpan holdDuration) => new(
        timeConstant,
        holdDuration,
        _config.RecoverySampleCount,
        TelemetryMetricRanges.MinimumLoadPercent,
        TelemetryMetricRanges.MaximumLoadPercent);

    private static bool IsCritical(double? value, double threshold) => value is not null && value >= threshold;

    private static double? LatestValid(double? previousValue, TrackedMetric metric) =>
        metric.Status == MetricStatus.Valid && metric.Value is not null ? metric.Value : previousValue;

    private static string ConflictNotificationKey(string processName) =>
        $"conflict:{Path.GetFileNameWithoutExtension(processName).ToLowerInvariant()}";

    private static string FormatDeviceNames(IReadOnlyList<string> deviceNames) =>
        deviceNames.Count == 0 ? "<none>" : string.Join(", ", deviceNames);

    private void NotifyBestEffort(string key, string message)
    {
        try
        {
            _notifier.Notify(key, message);
        }
        catch (Exception exception)
        {
            LogError("notification", exception);
        }
    }

    private void LogError(string eventName, Exception exception)
    {
        try
        {
            _logger.LogError(eventName, exception.GetType().Name);
        }
        catch
        {
        }
    }
}
