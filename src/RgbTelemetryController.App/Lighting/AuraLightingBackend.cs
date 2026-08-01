using RgbTelemetryController.Core.Abstractions;
using RgbTelemetryController.Core.Color;
using RgbTelemetryController.Core.Configuration;
using RgbTelemetryController.Core.Lighting;

namespace RgbTelemetryController.App.Lighting;

public sealed class AuraDeviceMismatchException : InvalidOperationException
{
    public AuraDeviceMismatchException(IReadOnlyList<string> deviceNames)
        : base($"Required Aura devices are missing, duplicated, or have no usable lights: {string.Join(", ", deviceNames)}.")
    {
        DeviceNames = deviceNames;
    }

    public IReadOnlyList<string> DeviceNames { get; }
}

public sealed class AuraLightingBackend : ILightingBackend
{
    private const string GpuDeviceName = "Vga 1";
    private const string MotherboardDeviceName = "Mainboard_Master";
    private const string StripPrefix = "AddressableStrip ";

    private static readonly string[] RequiredDeviceNames =
    [
        GpuDeviceName,
        MotherboardDeviceName,
        $"{StripPrefix}1",
        $"{StripPrefix}2",
        $"{StripPrefix}3"
    ];

    private readonly Func<IAuraSdkFacade> _facadeFactory;
    private readonly AuraStaWorker _worker;
    private readonly TaskCompletionSource _disposeCompletion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private IAuraSdkFacade? _facade;
    private bool _acquired;
    private bool _devicesValidated;
    private int _disposeStarted;

    public AuraLightingBackend()
        : this(static () => new AuraSdkFacade())
    {
    }

    internal AuraLightingBackend(Func<IAuraSdkFacade> facadeFactory)
    {
        ArgumentNullException.ThrowIfNull(facadeFactory);
        _facadeFactory = facadeFactory;
        _worker = new AuraStaWorker();
    }

    public ValueTask AcquireAsync(CancellationToken cancellationToken)
    {
        ThrowIfDisposing();
        return _worker.InvokeAsync(AcquireCore, cancellationToken);
    }

    public ValueTask<IReadOnlyList<LightingDevice>> EnumerateAsync(CancellationToken cancellationToken)
    {
        ThrowIfDisposing();
        return _worker.InvokeAsync(EnumerateCore, cancellationToken);
    }

    public ValueTask ApplyAsync(
        LightingFrame frame,
        ChannelMapping mapping,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(mapping);
        ThrowIfDisposing();
        return _worker.InvokeAsync(() => ApplyCore(frame, mapping), cancellationToken);
    }

    public ValueTask IdentifyAsync(CancellationToken cancellationToken)
    {
        ThrowIfDisposing();
        return _worker.InvokeAsync(IdentifyCore, cancellationToken);
    }

    public ValueTask ReleaseAsync(CancellationToken cancellationToken)
    {
        ThrowIfDisposing();
        return _worker.InvokeAsync(ReleaseCore, cancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeStarted, 1) == 0)
        {
            _ = DisposeCoreAsync();
        }

        return new ValueTask(_disposeCompletion.Task);
    }

    private void AcquireCore()
    {
        if (_acquired)
        {
            return;
        }

        _facade ??= _facadeFactory();
        try
        {
            _facade.Acquire();
            _acquired = true;
            _devicesValidated = false;
        }
        catch
        {
            _facade.Dispose();
            _facade = null;
            throw;
        }
    }

    private IReadOnlyList<LightingDevice> EnumerateCore()
    {
        var facade = RequireAcquiredFacade();
        var devices = facade.Enumerate().ToArray();
        var mismatches = RequiredDeviceNames
            .Where(requiredName =>
            {
                var matches = devices.Where(device => device.Name == requiredName).ToArray();
                return matches.Length != 1 || matches[0].LightCount <= 0;
            })
            .ToArray();

        if (mismatches.Length > 0)
        {
            _devicesValidated = false;
            throw new AuraDeviceMismatchException(mismatches);
        }

        _devicesValidated = true;
        return devices;
    }

    private void ApplyCore(LightingFrame frame, ChannelMapping mapping)
    {
        var facade = RequireValidatedFacade();
        facade.Apply(DeviceName(mapping.Front), frame.Front);
        facade.Apply(DeviceName(mapping.WaterBlock), frame.WaterBlock);
        facade.Apply(DeviceName(mapping.Internal), frame.Internal);
        facade.Apply(GpuDeviceName, frame.Gpu);
        facade.Apply(MotherboardDeviceName, frame.Motherboard);
    }

    private void IdentifyCore()
    {
        var facade = RequireValidatedFacade();
        facade.Apply($"{StripPrefix}1", RgbColor.Red);
        facade.Apply($"{StripPrefix}2", RgbColor.Green);
        facade.Apply($"{StripPrefix}3", RgbColor.Blue);
    }

    private IAuraSdkFacade RequireValidatedFacade()
    {
        if (!_devicesValidated)
        {
            _ = EnumerateCore();
        }

        return RequireAcquiredFacade();
    }

    private IAuraSdkFacade RequireAcquiredFacade()
    {
        if (!_acquired || _facade is null)
        {
            throw new InvalidOperationException("Aura control has not been acquired.");
        }

        return _facade;
    }

    private void ReleaseCore()
    {
        if (!_acquired || _facade is null)
        {
            return;
        }

        try
        {
            _facade.Release();
        }
        finally
        {
            _acquired = false;
            _devicesValidated = false;
        }
    }

    private async Task DisposeCoreAsync()
    {
        Exception? failure = null;
        try
        {
            await _worker.InvokeAsync(CleanupFacade, CancellationToken.None);
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        try
        {
            await _worker.DisposeAsync();
        }
        catch (Exception exception)
        {
            failure ??= exception;
        }

        if (failure is null)
        {
            _disposeCompletion.TrySetResult();
        }
        else
        {
            _disposeCompletion.TrySetException(failure);
        }
    }

    private void CleanupFacade()
    {
        if (_facade is null)
        {
            return;
        }

        try
        {
            ReleaseCore();
        }
        finally
        {
            try
            {
                _facade.Dispose();
            }
            finally
            {
                _facade = null;
            }
        }
    }

    private static string DeviceName(ArgbChannel channel) => $"{StripPrefix}{(int)channel}";

    private void ThrowIfDisposing()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeStarted) != 0, this);
    }
}
