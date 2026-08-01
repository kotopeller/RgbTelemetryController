using System.Runtime.InteropServices;
using RgbTelemetryController.App.Sensors;

namespace RgbTelemetryController.App.Tests.Sensors;

public sealed class NvmlClientTests
{
    [Fact]
    public void Successful_reads_initialize_once_and_idempotent_disposal_shuts_down_once()
    {
        var native = new FakeNvmlNativeApi
        {
            Temperature = 57,
            GpuUtilization = 82
        };
        var client = new NvmlClient(native);

        Assert.True(client.TryReadGpu0(out var firstTemperature, out var firstUtilization));
        Assert.True(client.TryReadGpu0(out var secondTemperature, out var secondUtilization));
        client.Dispose();
        client.Dispose();

        Assert.Equal(57, firstTemperature);
        Assert.Equal(82, firstUtilization);
        Assert.Equal(57, secondTemperature);
        Assert.Equal(82, secondUtilization);
        Assert.Equal(1, native.InitializeCount);
        Assert.Equal(2, native.HandleCount);
        Assert.Equal(2, native.TemperatureCount);
        Assert.Equal(2, native.UtilizationCount);
        Assert.Equal(1, native.ShutdownCount);
        Assert.False(client.TryReadGpu0(out _, out _));
    }

    [Fact]
    public void Initialization_failure_returns_false_without_reading_or_shutting_down()
    {
        var native = new FakeNvmlNativeApi { InitializeStatus = 3 };
        using var client = new NvmlClient(native);

        Assert.False(client.TryReadGpu0(out var temperature, out var utilization));

        Assert.Equal(0, temperature);
        Assert.Equal(0, utilization);
        Assert.Equal(1, native.InitializeCount);
        Assert.Equal(0, native.HandleCount);
        Assert.Equal(0, native.ShutdownCount);
    }

    [Theory]
    [InlineData(NativeFailureStage.Handle)]
    [InlineData(NativeFailureStage.Temperature)]
    [InlineData(NativeFailureStage.Utilization)]
    public void Native_read_status_failure_returns_false_and_shutdown_remains_available(
        NativeFailureStage failureStage)
    {
        var native = new FakeNvmlNativeApi { FailureStage = failureStage };
        var client = new NvmlClient(native);

        Assert.False(client.TryReadGpu0(out var temperature, out var utilization));
        client.Dispose();

        Assert.Equal(0, temperature);
        Assert.Equal(0, utilization);
        Assert.Equal(1, native.ShutdownCount);
    }

    [Fact]
    public void Native_exception_is_contained_and_initialized_client_still_shuts_down()
    {
        var native = new FakeNvmlNativeApi
        {
            FailureStage = NativeFailureStage.Temperature,
            ThrowInsteadOfStatus = true
        };
        var client = new NvmlClient(native);

        Assert.False(client.TryReadGpu0(out _, out _));
        client.Dispose();

        Assert.Equal(1, native.ShutdownCount);
    }

    public enum NativeFailureStage
    {
        None,
        Handle,
        Temperature,
        Utilization
    }

    private sealed class FakeNvmlNativeApi : INvmlNativeApi
    {
        public uint InitializeStatus { get; set; }
        public NativeFailureStage FailureStage { get; set; }
        public bool ThrowInsteadOfStatus { get; set; }
        public uint Temperature { get; set; } = 50;
        public uint GpuUtilization { get; set; } = 75;
        public int InitializeCount { get; private set; }
        public int HandleCount { get; private set; }
        public int TemperatureCount { get; private set; }
        public int UtilizationCount { get; private set; }
        public int ShutdownCount { get; private set; }

        public uint Initialize()
        {
            InitializeCount++;
            return InitializeStatus;
        }

        public uint GetDeviceHandleByIndex(uint index, out IntPtr device)
        {
            HandleCount++;
            device = new IntPtr(42);
            return ResultFor(NativeFailureStage.Handle);
        }

        public uint GetTemperature(IntPtr device, uint sensorType, out uint temperature)
        {
            TemperatureCount++;
            temperature = Temperature;
            return ResultFor(NativeFailureStage.Temperature);
        }

        public uint GetUtilizationRates(IntPtr device, out uint gpu, out uint memory)
        {
            UtilizationCount++;
            gpu = GpuUtilization;
            memory = 10;
            return ResultFor(NativeFailureStage.Utilization);
        }

        public uint Shutdown()
        {
            ShutdownCount++;
            return 0;
        }

        private uint ResultFor(NativeFailureStage stage)
        {
            if (FailureStage != stage)
            {
                return 0;
            }

            if (ThrowInsteadOfStatus)
            {
                throw new ExternalException("native failure");
            }

            return 7;
        }
    }
}
