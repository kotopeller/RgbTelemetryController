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
                @"C:\app\runtime\AacVGAHal\VGA_Extra_x64.dll",
                @"C:\app\VGA_Extra_x64.dll",
                @"C:\Program Files\ASUS\AacVGAHal\VGA_Extra_x64.dll"
            ],
            candidates);
    }

    [Fact]
    public void A_card_already_on_the_static_effect_is_left_alone()
    {
        Assert.Empty(VgaExtraGpuZone.StaticEffectWrites(directMode: 0, effect: 1));
    }

    [Theory]
    [InlineData(0, 5)] // the card's default rainbow, which hides every colour write
    [InlineData(1, 1)] // direct mode shows the direct colours, not the effect colours we write
    public void Any_other_state_is_switched_to_the_static_effect_and_applied(int directMode, int effect)
    {
        Assert.Equal(
            [((ushort)0x8020, (byte)0), ((ushort)0x8021, (byte)1), ((ushort)0x80A0, (byte)1)],
            VgaExtraGpuZone.StaticEffectWrites(directMode, effect));
    }
}
