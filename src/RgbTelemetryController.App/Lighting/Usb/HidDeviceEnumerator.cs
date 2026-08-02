using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RgbTelemetryController.App.Lighting.Usb;

/// <summary>
/// Finds HID interface paths by vendor and product id. Every handle opened while
/// probing is closed here; callers reopen the path they want to keep.
/// </summary>
public static class HidDeviceEnumerator
{
    private const uint DigcfPresent = 0x00000002;
    private const uint DigcfDeviceInterface = 0x00000010;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareReadWrite = 0x00000003;
    private const uint OpenExisting = 3;

    private static readonly Guid HidClassGuid = new("4d1e55b2-f16f-11cf-88cb-001111000030");

    public static IReadOnlyList<string> FindDevicePaths(ushort vendorId, ushort productId)
    {
        var matches = new List<string>();
        var classGuid = HidClassGuid;
        var deviceInfoSet = NativeMethods.SetupDiGetClassDevsW(
            ref classGuid,
            IntPtr.Zero,
            IntPtr.Zero,
            DigcfPresent | DigcfDeviceInterface);

        if (deviceInfoSet == IntPtr.Zero || deviceInfoSet == new IntPtr(-1))
        {
            return matches;
        }

        try
        {
            var interfaceData = new NativeMethods.SpDeviceInterfaceData
            {
                CbSize = (uint)Marshal.SizeOf<NativeMethods.SpDeviceInterfaceData>()
            };

            for (uint index = 0; NativeMethods.SetupDiEnumDeviceInterfaces(
                     deviceInfoSet,
                     IntPtr.Zero,
                     ref classGuid,
                     index,
                     ref interfaceData); index++)
            {
                var path = ReadInterfacePath(deviceInfoSet, ref interfaceData);
                if (path is not null && Matches(path, vendorId, productId))
                {
                    matches.Add(path);
                }
            }
        }
        finally
        {
            _ = NativeMethods.SetupDiDestroyDeviceInfoList(deviceInfoSet);
        }

        return matches;
    }

    internal static SafeFileHandle OpenDevice(string devicePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(devicePath);
        return NativeMethods.CreateFileW(
            devicePath,
            GenericRead | GenericWrite,
            FileShareReadWrite,
            IntPtr.Zero,
            OpenExisting,
            0,
            IntPtr.Zero);
    }

    private static string? ReadInterfacePath(IntPtr deviceInfoSet, ref NativeMethods.SpDeviceInterfaceData interfaceData)
    {
        _ = NativeMethods.SetupDiGetDeviceInterfaceDetailW(
            deviceInfoSet,
            ref interfaceData,
            IntPtr.Zero,
            0,
            out var requiredSize,
            IntPtr.Zero);

        if (requiredSize == 0)
        {
            return null;
        }

        var buffer = Marshal.AllocHGlobal((int)requiredSize);
        try
        {
            // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA_W is 8 on x64: the DWORD plus
            // the alignment of the first WCHAR of the path, which starts at offset 4.
            Marshal.WriteInt32(buffer, 8);
            if (!NativeMethods.SetupDiGetDeviceInterfaceDetailW(
                    deviceInfoSet,
                    ref interfaceData,
                    buffer,
                    requiredSize,
                    out _,
                    IntPtr.Zero))
            {
                return null;
            }

            return Marshal.PtrToStringUni(buffer + 4);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static bool Matches(string devicePath, ushort vendorId, ushort productId)
    {
        using var handle = OpenDevice(devicePath);
        if (handle.IsInvalid)
        {
            return false;
        }

        var attributes = new NativeMethods.HiddAttributes
        {
            Size = (uint)Marshal.SizeOf<NativeMethods.HiddAttributes>()
        };

        return NativeMethods.HidD_GetAttributes(handle, ref attributes)
               && attributes.VendorId == vendorId
               && attributes.ProductId == productId;
    }

    internal static class NativeMethods
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct SpDeviceInterfaceData
        {
            public uint CbSize;
            public Guid InterfaceClassGuid;
            public uint Flags;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct HiddAttributes
        {
            public uint Size;
            public ushort VendorId;
            public ushort ProductId;
            public ushort VersionNumber;
        }

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        internal static extern IntPtr SetupDiGetClassDevsW(
            ref Guid classGuid,
            IntPtr enumerator,
            IntPtr parent,
            uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetupDiEnumDeviceInterfaces(
            IntPtr deviceInfoSet,
            IntPtr deviceInfoData,
            ref Guid interfaceClassGuid,
            uint memberIndex,
            ref SpDeviceInterfaceData deviceInterfaceData);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetupDiGetDeviceInterfaceDetailW(
            IntPtr deviceInfoSet,
            ref SpDeviceInterfaceData deviceInterfaceData,
            IntPtr deviceInterfaceDetailData,
            uint detailDataSize,
            out uint requiredSize,
            IntPtr deviceInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        internal static extern SafeFileHandle CreateFileW(
            string fileName,
            uint desiredAccess,
            uint shareMode,
            IntPtr securityAttributes,
            uint creationDisposition,
            uint flagsAndAttributes,
            IntPtr templateFile);

        [DllImport("hid.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool HidD_GetAttributes(SafeFileHandle device, ref HiddAttributes attributes);

        [DllImport("hid.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool HidD_SetOutputReport(SafeFileHandle device, byte[] buffer, uint bufferLength);

        [DllImport("hid.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool HidD_GetInputReport(SafeFileHandle device, byte[] buffer, uint bufferLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool WriteFile(
            SafeFileHandle device,
            byte[] buffer,
            uint bytesToWrite,
            out uint bytesWritten,
            IntPtr overlapped);
    }
}
