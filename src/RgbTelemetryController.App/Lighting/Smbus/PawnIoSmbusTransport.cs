using System.Reflection;
using System.Runtime.InteropServices;
using LibreHardwareMonitor.PawnIo;
using Microsoft.Win32;

namespace RgbTelemetryController.App.Lighting.Smbus;

/// <summary>
/// Reaches the system SMBus through the PawnIO driver's public C API (PawnIOLib.dll),
/// loading the SmbusI801 PawnIO module blob that ships embedded in LibreHardwareMonitorLib.
/// LibreHardwareMonitorLib's own <see cref="PawnIo"/> loader is internal to that assembly, so
/// this talks to the driver directly instead of reflecting into that private surface.
/// </summary>
public sealed class PawnIoSmbusTransport : ISmbusTransport
{
    private const string ModuleResource = "LibreHardwareMonitor.Resources.PawnIo.SmbusI801.bin";
    private const string MutexName = @"Global\Access_SMBUS.HTP.Method";
    private const string NotAvailableMessage =
        "PawnIO is not available. Install it from https://pawnio.eu/ and retry.";
    private const string ModuleNotAvailableMessage =
        "The SmbusI801 PawnIO module could not be loaded. Install PawnIO from https://pawnio.eu/ and retry.";
    private const string ControllerNotFoundMessage =
        "PawnIO could not identify a supported SMBus controller. Install PawnIO from https://pawnio.eu/ and retry.";
    private const string IdentityFunction = "ioctl_identity";

    // SmbusI801 module protocol, decoded from a known-good caller (RAMSPDToolkit's
    // SMBusPawnIO.I2CSMBusXfer, which drives the same PawnIO executor) rather than guessed.
    // It is a single generic transfer function, long[9] in / long[1] out:
    //   in[0] = target 7-bit SMBus address
    //   in[1] = direction: 0 = write, 1 = read (I2C_SMBUS_WRITE / I2C_SMBUS_READ)
    //   in[2] = command byte (the register)
    //   in[3] = protocol width: 2 = I2C_SMBUS_BYTE_DATA (single data byte)
    //   in[4] = data byte to write (ignored for reads)
    //   in[5..8] = unused, present only to fill the fixed 9-slot input buffer
    //   out[0] = the byte read back (only meaningful for reads)
    private const string XferFunction = "ioctl_smbus_xfer";
    private const int InputSlots = 9;
    private const int OutputSlots = 1;
    private const ulong DirectionWrite = 0;
    private const ulong DirectionRead = 1;
    private const ulong ByteDataProtocol = 2;

    private readonly IntPtr _handle;
    private readonly Mutex _busMutex;
    private bool _disposed;

    private PawnIoSmbusTransport(IntPtr handle, Mutex busMutex)
    {
        _handle = handle;
        _busMutex = busMutex;
    }

    public static PawnIoSmbusTransport Open()
    {
        var handle = IntPtr.Zero;
        var owned = false;
        try
        {
            var hr = NativeMethods.pawnio_open(out handle);
            if (hr < 0 || handle == IntPtr.Zero)
            {
                // PawnIOLib.h does not document whether a failing hr can still leave a
                // non-zero handle that must not be closed. Undocumented, so we don't guess:
                // the finally below closes whatever pawnio_open wrote whenever it is non-zero.
                throw new InvalidOperationException(NotAvailableMessage);
            }

            var moduleBytes = ReadModuleResource();
            hr = NativeMethods.pawnio_load(handle, moduleBytes, (UIntPtr)(uint)moduleBytes.Length);
            if (hr < 0)
            {
                throw new InvalidOperationException(ModuleNotAvailableMessage);
            }

            // The module must run its own PCI discovery of the I801 SMBus controller before
            // any transfer, or every ioctl_smbus_xfer fails uniformly with ERROR_NO_SUCH_DEVICE
            // regardless of slave address - matches the known-good caller (RAMSPDToolkit's
            // SMBusPawnIO), which runs this unconditionally right after loading the module.
            Identify(handle);

            var busMutex = new Mutex(false, MutexName);
            owned = true; // ownership of handle now transfers to the returned instance
            return new PawnIoSmbusTransport(handle, busMutex);
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            // EntryPointNotFoundException can fire on pawnio_load (e.g. an older PawnIOLib.dll
            // missing that export) after pawnio_open already returned a real handle, so this
            // path still needs the finally below to run rather than closing here itself.
            throw new InvalidOperationException(NotAvailableMessage, exception);
        }
        finally
        {
            if (!owned && handle != IntPtr.Zero)
            {
                NativeMethods.pawnio_close(handle);
            }
        }
    }

    private static byte[] ReadModuleResource()
    {
        using var stream = typeof(PawnIo).Assembly.GetManifestResourceStream(ModuleResource)
            ?? throw new InvalidOperationException(ModuleNotAvailableMessage);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    // ioctl_identity output layout (from the known-good caller; not consumed here since we
    // only need discovery to have happened, but named for future diagnostics):
    //   out[0] = device name, 8 packed ASCII bytes
    //   out[1] = unused/undecoded by the known-good caller
    //   out[2] = PCI vendor/device/subsystem-vendor/subsystem-device, four packed 16-bit fields
    private static void Identify(IntPtr handle)
    {
        var input = new ulong[1];
        var output = new ulong[3];
        var hr = NativeMethods.pawnio_execute(
            handle,
            IdentityFunction,
            input,
            (UIntPtr)(uint)input.Length,
            output,
            (UIntPtr)(uint)output.Length,
            out _);
        if (hr < 0)
        {
            throw new InvalidOperationException(ControllerNotFoundMessage);
        }
    }

    public void WriteByte(byte address, byte register, byte value)
    {
        SmbusAddressGuard.ThrowIfForbidden(address);
        Execute(address, DirectionWrite, register, value);
    }

    public byte ReadByte(byte address, byte register)
    {
        SmbusAddressGuard.ThrowIfForbidden(address);
        var output = Execute(address, DirectionRead, register, 0);
        return (byte)output[0];
    }

    // One transaction at a time: another monitoring tool may own the same bus.
    private ulong[] Execute(byte address, ulong direction, byte register, byte data)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var input = new ulong[InputSlots];
        input[0] = address;
        input[1] = direction;
        input[2] = register;
        input[3] = ByteDataProtocol;
        input[4] = data;
        var output = new ulong[OutputSlots];

        var acquired = false;
        try
        {
            acquired = _busMutex.WaitOne(TimeSpan.FromMilliseconds(200), false);
            if (!acquired)
            {
                throw new InvalidOperationException("The system SMBus is busy.");
            }

            return ExecuteLocked(input, output);
        }
        catch (AbandonedMutexException)
        {
            acquired = true;
            return ExecuteLocked(input, output);
        }
        finally
        {
            if (acquired)
            {
                _busMutex.ReleaseMutex();
            }
        }
    }

    private ulong[] ExecuteLocked(ulong[] input, ulong[] output)
    {
        var hr = NativeMethods.pawnio_execute(
            _handle,
            XferFunction,
            input,
            (UIntPtr)(uint)input.Length,
            output,
            (UIntPtr)(uint)output.Length,
            out _);
        if (hr < 0)
        {
            throw new InvalidOperationException($"The PawnIO SmbusI801 module reported an error (HRESULT 0x{hr:X8}).");
        }

        return output;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        NativeMethods.pawnio_close(_handle);
        _busMutex.Dispose();
    }

    // PawnIOLib.dll's public, documented C API (PawnIOLib.h) - a stable surface, unlike
    // LibreHardwareMonitorLib's internal PawnIo class.
    private static class NativeMethods
    {
        private const string LibraryName = "PawnIOLib.dll";
        private const string DefaultInstallDirectory = @"C:\Program Files\PawnIO";

        static NativeMethods()
        {
            NativeLibrary.SetDllImportResolver(typeof(NativeMethods).Assembly, Resolve);
        }

        [DllImport(LibraryName)]
        internal static extern int pawnio_open(out IntPtr handle);

        [DllImport(LibraryName)]
        internal static extern int pawnio_load(IntPtr handle, byte[] blob, UIntPtr size);

        [DllImport(LibraryName)]
        internal static extern int pawnio_execute(
            IntPtr handle,
            [MarshalAs(UnmanagedType.LPStr)] string name,
            ulong[] input,
            UIntPtr inSize,
            ulong[] output,
            UIntPtr outSize,
            out UIntPtr returnSize);

        [DllImport(LibraryName)]
        internal static extern int pawnio_close(IntPtr handle);

        // PawnIOLib.dll's install folder is not on PATH (LoadLibraryW fails with error 126),
        // so resolve it explicitly from the installer's registered install location, falling
        // back to the known default install path.
        private static IntPtr Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
        {
            if (libraryName != LibraryName)
            {
                return IntPtr.Zero;
            }

            var installDirectory = Registry.LocalMachine
                .OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO")
                ?.GetValue("InstallLocation") as string
                ?? DefaultInstallDirectory;

            return NativeLibrary.Load(Path.Combine(installDirectory, LibraryName));
        }
    }
}
