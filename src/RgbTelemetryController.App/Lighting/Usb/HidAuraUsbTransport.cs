using Microsoft.Win32.SafeHandles;
using static RgbTelemetryController.App.Lighting.Usb.HidDeviceEnumerator;

namespace RgbTelemetryController.App.Lighting.Usb;

/// <summary>
/// Report-level access to the board's AURA LED Controller. Feature-style reports are
/// used because the writable interface has no interrupt out endpoint.
/// </summary>
public sealed class HidAuraUsbTransport : IAuraUsbTransport
{
    public const ushort VendorId = 0x0B05;
    public const ushort ProductId = 0x19AF;
    public const int ReportLength = 65;

    private readonly SafeFileHandle _device;
    private bool _disposed;

    private HidAuraUsbTransport(SafeFileHandle device) => _device = device;

    public static HidAuraUsbTransport Open()
    {
        foreach (var path in FindDevicePaths(VendorId, ProductId))
        {
            var device = OpenDevice(path);
            if (device.IsInvalid)
            {
                device.Dispose();
                continue;
            }

            return new HidAuraUsbTransport(device);
        }

        throw new InvalidOperationException(
            $"No writable AURA LED Controller interface (VID 0x{VendorId:X4}, PID 0x{ProductId:X4}) could be opened.");
    }

    public void WriteReport(ReadOnlySpan<byte> report)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var buffer = CopyToReportBuffer(report);

        // The interrupt endpoint first: this firmware acknowledges SET_REPORT control
        // transfers and then ignores them, so a successful HidD_SetOutputReport proves
        // nothing. WriteFile is what the vendor stack uses.
        if (NativeMethods.WriteFile(_device, buffer, (uint)buffer.Length, out var written, nint.Zero)
            && written == buffer.Length)
        {
            return;
        }

        if (!NativeMethods.HidD_SetOutputReport(_device, buffer, (uint)buffer.Length))
        {
            throw new InvalidOperationException("The AURA LED Controller rejected an output report.");
        }
    }

    public int ReadReport(Span<byte> report)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var buffer = new byte[ReportLength];
        buffer[0] = report.Length > 0 ? report[0] : (byte)0x00;
        if (!NativeMethods.HidD_GetInputReport(_device, buffer, (uint)buffer.Length))
        {
            return 0;
        }

        var length = Math.Min(report.Length, buffer.Length);
        buffer.AsSpan(0, length).CopyTo(report);
        return length;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _device.Dispose();
    }

    private static byte[] CopyToReportBuffer(ReadOnlySpan<byte> report)
    {
        if (report.Length > ReportLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(report),
                report.Length,
                $"An Aura report is at most {ReportLength} bytes.");
        }

        var buffer = new byte[ReportLength];
        report.CopyTo(buffer);
        return buffer;
    }
}
