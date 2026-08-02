using System.Runtime.InteropServices;
using RgbTelemetryController.Core.Color;

namespace RgbTelemetryController.App.Lighting.Vga;

/// <summary>
/// The graphics card's lighting, driven through ASUS's own VGA_Extra library.
///
/// The card answers neither NVIDIA's illumination API (it reports zero zones) nor the i2c
/// addresses reachable through NvAPI_I2CReadEx, so this library is the only way in that does
/// not require the Armoury Crate service to be running. Only the library files are needed.
/// </summary>
public sealed class VgaExtraGpuZone : IGpuLightingZone
{
    private const string LibraryDirectory = @"ASUS\AacVGAHal";
    private const string LibraryName = "VGA_Extra_x64.dll";
    private const int Card = 0;
    private const int Zone = 0;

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

        yield return Path.Combine(baseDirectory, "AacVGAHal", LibraryName);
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

        return new VgaExtraGpuZone(setColor, count);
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

    private static class NativeMethods
    {
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool SetDllDirectory(string? path);

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr LoadLibraryW(string path);

        [DllImport("kernel32", CharSet = CharSet.Ansi, SetLastError = true, BestFitMapping = false)]
        public static extern IntPtr GetProcAddress(IntPtr module, string name);
    }
}
