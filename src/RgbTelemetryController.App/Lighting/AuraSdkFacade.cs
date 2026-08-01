using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Microsoft.CSharp.RuntimeBinder;
using RgbTelemetryController.Core.Abstractions;
using RgbTelemetryController.Core.Color;

namespace RgbTelemetryController.App.Lighting;

internal interface IAuraSdkFacade : IDisposable
{
    void Acquire();

    IReadOnlyList<LightingDevice> Enumerate();

    void Apply(string deviceName, RgbColor color);

    void ApplyAll(RgbColor color);

    void Release();
}

internal sealed class AuraSdkFacade : IAuraSdkFacade
{
    private const string ProgId = "aura.sdk.1";

    private readonly Dictionary<string, object> _devicesByName = new(StringComparer.Ordinal);
    private readonly HashSet<string> _duplicateDeviceNames = new(StringComparer.Ordinal);
    private readonly List<object> _ownedDevices = [];
    private readonly Func<object> _sdkFactory;
    private readonly Action<object> _finalRelease;
    private object? _sdk;
    private object? _devicesCollection;
    private int? _ownerThreadId;
    private bool _disposed;

    public AuraSdkFacade()
        : this(CreateSdk, FinalReleaseComObject)
    {
    }

    internal AuraSdkFacade(Func<object> sdkFactory, Action<object> finalRelease)
    {
        ArgumentNullException.ThrowIfNull(sdkFactory);
        ArgumentNullException.ThrowIfNull(finalRelease);
        _sdkFactory = sdkFactory;
        _finalRelease = finalRelease;
    }

    public void Acquire()
    {
        ThrowIfDisposed();
        BindOrVerifyThread();
        if (_sdk is not null)
        {
            return;
        }

        object? sdk = null;
        try
        {
            sdk = _sdkFactory();
            ((dynamic)sdk).SwitchMode();
            _sdk = sdk;
        }
        catch
        {
            try
            {
                FinalRelease(sdk);
            }
            catch
            {
                // Preserve the acquisition failure while still attempting cleanup.
            }

            throw;
        }
    }

    public IReadOnlyList<LightingDevice> Enumerate()
    {
        var sdk = RequireSdk();
        ThrowIfFailure(ReleaseEnumeratedDevices());

        try
        {
            _devicesCollection = ((dynamic)sdk).Enumerate(0u)
                ?? throw new InvalidOperationException("Aura SDK returned no device collection.");
            var count = Convert.ToInt32(((dynamic)_devicesCollection).Count, CultureInfo.InvariantCulture);
            var result = new List<LightingDevice>(Math.Max(0, count));

            for (var index = 0; index < count; index++)
            {
                object? device = ((dynamic)_devicesCollection).Item(index);
                if (device is null)
                {
                    continue;
                }

                var retained = false;
                try
                {
                    var name = Convert.ToString(((dynamic)device).Name, CultureInfo.InvariantCulture) ?? string.Empty;
                    var lightCount = ReadUsableLightCount(device);
                    result.Add(new LightingDevice(name, lightCount));

                    _ownedDevices.Add(device);
                    retained = true;
                    if (!_duplicateDeviceNames.Contains(name)
                        && !_devicesByName.TryAdd(name, device))
                    {
                        _devicesByName.Remove(name);
                        _duplicateDeviceNames.Add(name);
                    }
                }
                finally
                {
                    if (!retained)
                    {
                        FinalRelease(device);
                    }
                }
            }

            return result;
        }
        catch (Exception exception)
        {
            ThrowIfFailure(ReleaseEnumeratedDevices(exception));
            throw;
        }
    }

    public void Apply(string deviceName, RgbColor color)
    {
        _ = RequireSdk();
        if (!_devicesByName.TryGetValue(deviceName, out var device))
        {
            throw new InvalidOperationException($"Aura device '{deviceName}' has not been enumerated.");
        }

        ApplyToDevice(device, deviceName, color);
    }

    public void ApplyAll(RgbColor color)
    {
        _ = RequireSdk();
        Exception? firstFailure = null;
        foreach (var device in _ownedDevices)
        {
            try
            {
                var name = Convert.ToString(((dynamic)device).Name, CultureInfo.InvariantCulture) ?? string.Empty;
                ApplyToDevice(device, name, color);
            }
            catch (Exception exception)
            {
                firstFailure ??= exception;
            }
        }

        ThrowIfFailure(firstFailure);
    }

    private void ApplyToDevice(object device, string deviceName, RgbColor color)
    {
        object? lights = null;
        try
        {
            lights = ((dynamic)device).Lights
                ?? throw new InvalidOperationException($"Aura device '{deviceName}' has no lights collection.");
            var count = Convert.ToInt32(((dynamic)lights).Count, CultureInfo.InvariantCulture);
            if (count <= 0)
            {
                throw new InvalidOperationException($"Aura device '{deviceName}' has no usable lights.");
            }

            for (var index = 0; index < count; index++)
            {
                object? light = null;
                try
                {
                    light = ((dynamic)lights).Item(index)
                        ?? throw new InvalidOperationException($"Aura device '{deviceName}' returned an empty light at index {index}.");
                    ((dynamic)light).Red = color.R;
                    ((dynamic)light).Green = color.G;
                    ((dynamic)light).Blue = color.B;
                }
                finally
                {
                    FinalRelease(light);
                }
            }

            ((dynamic)device).Apply();
        }
        finally
        {
            FinalRelease(lights);
        }
    }

    public void Release()
    {
        if (_sdk is null)
        {
            return;
        }

        BindOrVerifyThread();
        var sdk = _sdk;
        _sdk = null;
        var releaseFailure = ReleaseEnumeratedDevices();

        try
        {
            ((dynamic)sdk).ReleaseControl(0u);
        }
        catch (Exception exception)
        {
            releaseFailure ??= exception;
        }

        try
        {
            FinalRelease(sdk);
        }
        catch (Exception exception)
        {
            releaseFailure ??= exception;
        }

        ThrowIfFailure(releaseFailure);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            Release();
        }
        finally
        {
            _disposed = true;
        }
    }

    private object RequireSdk()
    {
        ThrowIfDisposed();
        BindOrVerifyThread();
        return _sdk ?? throw new InvalidOperationException("Aura control has not been acquired.");
    }

    private void BindOrVerifyThread()
    {
        var currentThreadId = Environment.CurrentManagedThreadId;
        if (_ownerThreadId is null)
        {
            _ownerThreadId = currentThreadId;
        }
        else if (_ownerThreadId != currentThreadId)
        {
            throw new InvalidOperationException("Aura SDK access must remain on its owning STA thread.");
        }

        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
        {
            throw new InvalidOperationException("Aura SDK access requires an STA thread.");
        }
    }

    private int ReadUsableLightCount(object device)
    {
        object? lights = null;
        object? firstLight = null;
        Exception? failure = null;
        var usableLightCount = 0;
        try
        {
            lights = ((dynamic)device).Lights;
            if (lights is not null)
            {
                var count = Convert.ToInt32(((dynamic)lights).Count, CultureInfo.InvariantCulture);
                if (count > 0)
                {
                    firstLight = ((dynamic)lights).Item(0);
                    usableLightCount = firstLight is null ? 0 : count;
                }

            }
        }
        catch (Exception exception) when (exception is COMException
                                           or RuntimeBinderException
                                           or MissingMemberException
                                           or InvalidCastException
                                           or FormatException
                                           or OverflowException)
        {
            usableLightCount = 0;
        }
        catch (Exception exception)
        {
            failure = exception;
        }
        finally
        {
            try
            {
                FinalRelease(firstLight);
            }
            catch (Exception exception)
            {
                failure ??= exception;
            }

            try
            {
                FinalRelease(lights);
            }
            catch (Exception exception)
            {
                failure ??= exception;
            }
        }

        ThrowIfFailure(failure);
        return usableLightCount;
    }

    private Exception? ReleaseEnumeratedDevices(Exception? firstFailure = null)
    {
        _devicesByName.Clear();
        _duplicateDeviceNames.Clear();
        for (var index = _ownedDevices.Count - 1; index >= 0; index--)
        {
            try
            {
                FinalRelease(_ownedDevices[index]);
            }
            catch (Exception exception)
            {
                firstFailure ??= exception;
            }
        }

        _ownedDevices.Clear();
        var devicesCollection = _devicesCollection;
        _devicesCollection = null;
        try
        {
            FinalRelease(devicesCollection);
        }
        catch (Exception exception)
        {
            firstFailure ??= exception;
        }

        return firstFailure;
    }

    private void FinalRelease(object? value)
    {
        if (value is not null)
        {
            _finalRelease(value);
        }
    }

    private static object CreateSdk()
    {
        var sdkType = Type.GetTypeFromProgID(ProgId, throwOnError: true)!;
        return Activator.CreateInstance(sdkType)
            ?? throw new InvalidOperationException($"Could not create Aura SDK COM server '{ProgId}'.");
    }

    private static void FinalReleaseComObject(object value)
    {
        if (Marshal.IsComObject(value))
        {
            _ = Marshal.FinalReleaseComObject(value);
        }
    }

    private static void ThrowIfFailure(Exception? failure)
    {
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
