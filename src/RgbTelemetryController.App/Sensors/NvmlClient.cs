using System.Runtime.InteropServices;

namespace RgbTelemetryController.App.Sensors;

public interface INvmlClient : IDisposable
{
    bool TryReadGpu0(out double temperatureC, out double utilizationPercent);
}

public sealed class NvmlClient : INvmlClient
{
    private const uint Success = 0;
    private const uint TemperatureSensorGpu = 0;
    private readonly object _sync = new();
    private bool _disposed;
    private bool _initialized;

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
                    if (NativeMethods.Initialize() != Success)
                    {
                        return false;
                    }

                    _initialized = true;
                }

                if (NativeMethods.GetDeviceHandleByIndex(0, out var device) != Success
                    || NativeMethods.GetTemperature(device, TemperatureSensorGpu, out var temperature) != Success
                    || NativeMethods.GetUtilizationRates(device, out var utilization) != Success)
                {
                    return false;
                }

                temperatureC = temperature;
                utilizationPercent = utilization.Gpu;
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
                _ = NativeMethods.Shutdown();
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

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlUtilization
    {
        internal uint Gpu;
        internal uint Memory;
    }
}
