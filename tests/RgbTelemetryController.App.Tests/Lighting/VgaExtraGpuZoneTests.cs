using RgbTelemetryController.App.Lighting.Vga;

namespace RgbTelemetryController.App.Tests.Lighting;

public sealed class VgaExtraGpuZoneTests
{
    [Fact]
    public void A_copy_beside_the_application_is_preferred_over_the_asus_installation()
    {
        var candidates = VgaExtraGpuZone.CandidatePaths(@"C:\app", @"C:\Program Files").ToArray();

        Assert.Equal(
            [
                @"C:\app\AacVGAHal\VGA_Extra_x64.dll",
                @"C:\app\VGA_Extra_x64.dll",
                @"C:\Program Files\ASUS\AacVGAHal\VGA_Extra_x64.dll"
            ],
            candidates);
    }
}
