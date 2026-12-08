using System.Runtime.InteropServices;
using RgbTelemetryController.Core.Color;

namespace RgbTelemetryController.App.Lighting.Vga;

/// <summary>
/// The graphics card's lighting, driven through ASUS's own VGA_Extra library.
///
/// The card reports zero zones to NVIDIA's illumination API, and public NvAPI_I2CReadEx reaches
/// its ENE controller at 0x67 only intermittently, so this library is the only dependable way in
/// that does not require the Armoury Crate service to be running. Only the library files are needed.
/// </summary>
public sealed class VgaExtraGpuZone : IGpuLightingZone
{
    private const string LibraryDirectory = @"ASUS\AacVGAHal";
    private const string LibraryName = "VGA_Extra_x64.dll";
    private const string VendorLibraryName = "Vendor_x64.dll";
    private const int Card = 0;
    private const int Zone = 0;

    // ENE register map, the same one the mainboard controller used over SMBus.
    private const ushort DirectModeRegister = 0x8020;
    private const ushort EffectRegister = 0x8021;
    private const ushort ApplyRegister = 0x80A0;
    private const byte StaticEffect = 1;

    private readonly SetAddrLedColor _setColor;
    private readonly IntPtr _colors;
    private readonly int _ledCount;
    private bool _disposed;

    private VgaExtraGpuZone(SetAddrLedColor setColor, int ledCount)
    {
        _setColor = setColor;
        _ledCount = ledCount;
        _colors = Marshal.AllocHGlobal(ledCount * sizeof(int));
    }

    /// <summary>The library's path, or null when none of the places we look holds it.</summary>
    public static string? LibraryPath =>
        CandidatePaths(
            AppContext.BaseDirectory,
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles))
        .FirstOrDefault(File.Exists);

    /// <summary>
    /// Where the library may live, nearest first: a copy shipped beside the application outlives
    /// an Armoury Crate uninstall, which takes the ASUS directory with it.
    /// </summary>
    public static IEnumerable<string> CandidatePaths(string baseDirectory, string programFiles)
    {
        ArgumentNullException.ThrowIfNull(baseDirectory);
        ArgumentNullException.ThrowIfNull(programFiles);

        yield return Path.Combine(baseDirectory, "runtime", "AacVGAHal", LibraryName);
        yield return Path.Combine(baseDirectory, LibraryName);
        yield return Path.Combine(programFiles, LibraryDirectory, LibraryName);
    }

    /// <summary>Opens the card's lighting, or returns null when it cannot be reached.</summary>
    public static VgaExtraGpuZone? TryOpen()
    {
        var path = LibraryPath;
        if (path is null)
        {
            return null;
        }

        // The library resolves Vendor_x64.dll beside itself, which only works from its own directory.
        _ = NativeMethods.SetDllDirectory(Path.GetDirectoryName(path));
        var module = NativeMethods.LoadLibraryW(path);
        if (module == IntPtr.Zero)
        {
            return null;
        }

        var loadVendor = Bind<NoArguments>(module, "LoadVenderDLL");
        var detect = Bind<OneArgument>(module, "DetectControlIC");
        var ledCount = Bind<GetLedCount>(module, "fnGetLedCount");
        var setColor = Bind<SetAddrLedColor>(module, "fnSetAddrLEDColor");
        if (loadVendor is null || detect is null || ledCount is null || setColor is null)
        {
            return null;
        }

        if (loadVendor() == 0 || detect(Card) == 0)
        {
            return null;
        }

        var count = 0;
        if (ledCount(Card, Zone, ref count) == 0 || count <= 0)
        {
            return null;
        }

        EnsureStaticEffect();
        return new VgaExtraGpuZone(setColor, count);
    }

    /// <summary>
    /// The register writes that put the controller on the static effect, or none when it already
    /// runs it. fnSetAddrLEDColor fills the effect colours, which only the static effect shows:
    /// on any other effect the card keeps animating and the writes change nothing.
    /// </summary>
    public static IReadOnlyList<(ushort Register, byte Value)> StaticEffectWrites(int directMode, int effect) =>
        directMode == 0 && effect == StaticEffect
            ? []
            : [(DirectModeRegister, 0), (EffectRegister, StaticEffect), (ApplyRegister, 1)];

    /// <summary>
    /// The card forgets the effect Armoury Crate once set when it is reset, and falls back to its
    /// default rainbow. Best effort: when the registers cannot be read nothing is written.
    /// </summary>
    private static void EnsureStaticEffect()
    {
        var vendor = NativeMethods.GetModuleHandleW(VendorLibraryName);
        var read = vendor == IntPtr.Zero ? null : Bind<VendorI2c>(vendor, "ReadI2C");
        var write = vendor == IntPtr.Zero ? null : Bind<VendorI2c>(vendor, "WriteI2C");
        if (read is null || write is null)
        {
            return;
        }

        using var bus = new EneBus(read, write);
        var directMode = bus.ReadRegister(DirectModeRegister);
        var effect = bus.ReadRegister(EffectRegister);
        if (directMode < 0 || effect < 0)
        {
            return;
        }

        foreach (var (register, value) in StaticEffectWrites(directMode, effect))
        {
            bus.WriteRegister(register, value);
        }
    }

    public void Write(RgbColor color)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // The library reads one packed dword per LED and splits it low byte first.
        var packed = color.R | (color.G << 8) | (color.B << 16);
        for (var index = 0; index < _ledCount; index++)
        {
            Marshal.WriteInt32(_colors, index * sizeof(int), packed);
        }

        _ = _setColor(Card, _colors, _ledCount, Zone);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Marshal.FreeHGlobal(_colors);
    }

    private static T? Bind<T>(IntPtr module, string name) where T : Delegate
    {
        var address = NativeMethods.GetProcAddress(module, name);
        return address == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(address);
    }

    private delegate int NoArguments();

    private delegate int OneArgument(int card);

    private delegate int GetLedCount(int card, int zone, ref int count);

    private delegate byte SetAddrLedColor(int card, IntPtr colors, int count, int zone);

    private delegate byte VendorI2c(IntPtr card, IntPtr transaction);

    /// <summary>
    /// ENE register access through Vendor_x64.dll's ReadI2C and WriteI2C, with the card and
    /// transaction blocks laid out exactly as VGA_Extra builds them for an NVIDIA card.
    /// A register is selected by writing it big-endian to port 0x00, then read from port 0x81
    /// or written to port 0x01.
    /// </summary>
    private sealed class EneBus : IDisposable
    {
        private const byte Device = 0xCE; // 0x67, in the 8-bit form VGA_Extra passes
        private const int CardBlockSize = 44;
        private const int TransactionSize = 64;

        private readonly VendorI2c _read;
        private readonly VendorI2c _write;
        private readonly IntPtr _card = Marshal.AllocHGlobal(CardBlockSize);
        private readonly IntPtr _transaction = Marshal.AllocHGlobal(TransactionSize);
        private readonly IntPtr _port = Marshal.AllocHGlobal(1);
        private readonly IntPtr _data = Marshal.AllocHGlobal(2);

        public EneBus(VendorI2c read, VendorI2c write)
        {
            _read = read;
            _write = write;
        }

        /// <summary>The register's value, or -1 when the controller did not answer.</summary>
        public int ReadRegister(ushort register)
        {
            if (!Select(register))
            {
                return -1;
            }

            Marshal.WriteByte(_data, 0, 0);
            return Transfer(_read, 0x81, 1) ? Marshal.ReadByte(_data, 0) : -1;
        }

        public void WriteRegister(ushort register, byte value)
        {
            if (Select(register))
            {
                Marshal.WriteByte(_data, 0, value);
                _ = Transfer(_write, 0x01, 1);
            }
        }

        public void Dispose()
        {
            Marshal.FreeHGlobal(_card);
            Marshal.FreeHGlobal(_transaction);
            Marshal.FreeHGlobal(_port);
            Marshal.FreeHGlobal(_data);
        }

        private bool Select(ushort register)
        {
            Marshal.WriteByte(_data, 0, (byte)(register >> 8));
            Marshal.WriteByte(_data, 1, (byte)register);
            return Transfer(_write, 0x00, 2);
        }

        private bool Transfer(VendorI2c operation, byte port, int length)
        {
            Clear(_card, CardBlockSize);
            Marshal.WriteInt32(_card, 0x20, Card);

            Clear(_transaction, TransactionSize);
            Marshal.WriteByte(_port, 0, port);
            Marshal.WriteInt32(_transaction, 0x00, 0x10040);
            Marshal.WriteInt32(_transaction, 0x04, 1);
            Marshal.WriteByte(_transaction, 0x14, Device);
            Marshal.WriteInt32(_transaction, 0x18, 1);
            Marshal.WriteInt32(_transaction, 0x1C, length);
            Marshal.WriteInt32(_transaction, 0x20, 100);
            Marshal.WriteIntPtr(_transaction, 0x28, _port);
            Marshal.WriteIntPtr(_transaction, 0x30, _data);
            return operation(_card, _transaction) != 0;
        }

        private static void Clear(IntPtr block, int size)
        {
            for (var offset = 0; offset < size; offset++)
            {
                Marshal.WriteByte(block, offset, 0);
            }
        }
    }

    private static class NativeMethods
    {
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr GetModuleHandleW(string name);

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SetDllDirectory(string? path);

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr LoadLibraryW(string path);

        [DllImport("kernel32", CharSet = CharSet.Ansi, SetLastError = true, BestFitMapping = false)]
        public static extern IntPtr GetProcAddress(IntPtr module, string name);
    }
}
