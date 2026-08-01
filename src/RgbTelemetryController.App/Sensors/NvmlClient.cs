using System.Runtime.InteropServices;

namespace RgbTelemetryController.App.Sensors;

public interface INvmlClient : IDisposable
{
    bool TryReadGpu0(out double temperatureC, out double utilizationPercent);
}

internal interface INvmlNativeApi
{
    uint Initialize();

    uint GetDeviceHandleByIndex(uint index, out IntPtr device);

    uint GetTemperature(IntPtr device, uint sensorType, out uint temperature);

    uint GetUtilizationRates(IntPtr device, out uint gpu, out uint memory);

    uint Shutdown();
}

public sealed class NvmlClient : INvmlClient
{
    private const uint Success = 0;
    private const uint TemperatureSensorGpu = 0;
    private readonly object _sync = new();
    private readonly INvmlNativeApi _native;
    private bool _disposed;
    private bool _initialized;

    public NvmlClient()
        : this(PInvokeNvmlNativeApi.Instance)
    {
    }

    internal NvmlClient(INvmlNativeApi native)
    {
        _native = native ?? throw new ArgumentNullException(nameof(native));
    }

    public bool TryReadGpu0(out double temperatureC, out double utilizationPercent)
    {
        lock (_sync)
        {
            temperatureC = default;
            utilizationPercent = default;

            if (_disposed)
            {
                return false;
            }

            try
            {
                if (!_initialized)
                {
                    if (_native.Initialize() != Success)
                    {
                        return false;
                    }

                    _initialized = true;
                }

                if (_native.GetDeviceHandleByIndex(0, out var device) != Success
                    || _native.GetTemperature(device, TemperatureSensorGpu, out var temperature) != Success
                    || _native.GetUtilizationRates(device, out var gpuUtilization, out _) != Success)
                {
                    return false;
                }

                temperatureC = temperature;
                utilizationPercent = gpuUtilization;
                return true;
            }
            catch (DllNotFoundException)
            {
                return false;
            }
            catch (EntryPointNotFoundException)
            {
                return false;
            }
            catch (BadImageFormatException)
            {
                return false;
            }
            catch (ExternalException)
            {
                return false;
            }
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (!_initialized)
            {
                return;
            }

            _initialized = false;
            try
            {
                _ = _native.Shutdown();
            }
            catch (DllNotFoundException)
            {
            }
            catch (EntryPointNotFoundException)
            {
            }
            catch (BadImageFormatException)
            {
            }
            catch (ExternalException)
            {
            }
        }
    }

    private static class NativeMethods
    {
        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlInit_v2")]
        internal static extern uint Initialize();

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlDeviceGetHandleByIndex_v2")]
        internal static extern uint GetDeviceHandleByIndex(uint index, out IntPtr device);

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlDeviceGetTemperature")]
        internal static extern uint GetTemperature(IntPtr device, uint sensorType, out uint temperature);

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlDeviceGetUtilizationRates")]
        internal static extern uint GetUtilizationRates(IntPtr device, out NvmlUtilization utilization);

        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "nvmlShutdown")]
        internal static extern uint Shutdown();
    }

    private sealed class PInvokeNvmlNativeApi : INvmlNativeApi
    {
        public static PInvokeNvmlNativeApi Instance { get; } = new();

        public uint Initialize() => NativeMethods.Initialize();

        public uint GetDeviceHandleByIndex(uint index, out IntPtr device) =>
            NativeMethods.GetDeviceHandleByIndex(index, out device);

        public uint GetTemperature(IntPtr device, uint sensorType, out uint temperature) =>
            NativeMethods.GetTemperature(device, sensorType, out temperature);

        public uint GetUtilizationRates(IntPtr device, out uint gpu, out uint memory)
        {
            var status = NativeMethods.GetUtilizationRates(device, out var utilization);
            gpu = utilization.Gpu;
            memory = utilization.Memory;
            return status;
        }

        public uint Shutdown() => NativeMethods.Shutdown();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlUtilization
    {
        internal uint Gpu;
        internal uint Memory;
    }
}
