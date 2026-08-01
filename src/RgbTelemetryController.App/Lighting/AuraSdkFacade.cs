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

    void Release();
}

internal sealed class AuraSdkFacade : IAuraSdkFacade
{
    private const string ProgId = "aura.sdk.1";

    private readonly Dictionary<string, object> _devicesByName = new(StringComparer.Ordinal);
    private readonly List<object> _ownedDevices = [];
    private object? _sdk;
    private object? _devicesCollection;
    private int? _ownerThreadId;
    private bool _disposed;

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
            var sdkType = Type.GetTypeFromProgID(ProgId, throwOnError: true)!;
            sdk = Activator.CreateInstance(sdkType)
                ?? throw new InvalidOperationException($"Could not create Aura SDK COM server '{ProgId}'.");
            ((dynamic)sdk).SwitchMode();
            _sdk = sdk;
        }
        catch
        {
            FinalRelease(sdk);
            throw;
        }
    }

    public IReadOnlyList<LightingDevice> Enumerate()
    {
        var sdk = RequireSdk();
        ReleaseEnumeratedDevices();

        try
        {
            _devicesCollection = ((dynamic)sdk).Enumerate(0u)
                ?? throw new InvalidOperationException("Aura SDK returned no device collection.");
            var count = Convert.ToInt32(((dynamic)_devicesCollection).Count, CultureInfo.InvariantCulture);
            var result = new List<LightingDevice>(Math.Max(0, count));

            for (var index = 1; index <= count; index++)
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

                    if (!_devicesByName.ContainsKey(name))
                    {
                        _devicesByName.Add(name, device);
                        _ownedDevices.Add(device);
                        retained = true;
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
        catch
        {
            ReleaseEnumeratedDevices();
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

            for (var index = 1; index <= count; index++)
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
        Exception? releaseFailure = null;

        ReleaseEnumeratedDevices();
        try
        {
            ((dynamic)sdk).ReleaseControl(0u);
        }
        catch (Exception exception)
        {
            releaseFailure = exception;
        }
        finally
        {
            _sdk = null;
            FinalRelease(sdk);
        }

        if (releaseFailure is not null)
        {
            ExceptionDispatchInfo.Capture(releaseFailure).Throw();
        }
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

    private static int ReadUsableLightCount(object device)
    {
        object? lights = null;
        object? firstLight = null;
        try
        {
            lights = ((dynamic)device).Lights;
            if (lights is null)
            {
                return 0;
            }

            var count = Convert.ToInt32(((dynamic)lights).Count, CultureInfo.InvariantCulture);
            if (count <= 0)
            {
                return 0;
            }

            firstLight = ((dynamic)lights).Item(1);
            return firstLight is null ? 0 : count;
        }
        catch (Exception exception) when (exception is COMException
                                           or RuntimeBinderException
                                           or MissingMemberException
                                           or InvalidCastException
                                           or FormatException
                                           or OverflowException)
        {
            return 0;
        }
        finally
        {
            FinalRelease(firstLight);
            FinalRelease(lights);
        }
    }

    private void ReleaseEnumeratedDevices()
    {
        _devicesByName.Clear();
        for (var index = _ownedDevices.Count - 1; index >= 0; index--)
        {
            FinalRelease(_ownedDevices[index]);
        }

        _ownedDevices.Clear();
        FinalRelease(_devicesCollection);
        _devicesCollection = null;
    }

    private static void FinalRelease(object? value)
    {
        if (value is not null && Marshal.IsComObject(value))
        {
            _ = Marshal.FinalReleaseComObject(value);
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
