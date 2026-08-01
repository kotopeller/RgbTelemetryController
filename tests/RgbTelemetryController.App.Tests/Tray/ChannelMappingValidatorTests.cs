using RgbTelemetryController.App.Tray;
using RgbTelemetryController.Core.Configuration;

namespace RgbTelemetryController.App.Tests.Tray;

public sealed class ChannelMappingValidatorTests
{
    [Fact]
    public void Three_unique_channels_are_valid()
    {
        Assert.True(ChannelMappingValidator.TryCreate(1, 2, 3, out var mapping, out var error));
        Assert.Equal(
            new ChannelMapping(ArgbChannel.Strip1, ArgbChannel.Strip2, ArgbChannel.Strip3),
            mapping);
        Assert.Null(error);
    }

    [Fact]
    public void Duplicate_channels_are_rejected()
    {
        Assert.False(ChannelMappingValidator.TryCreate(1, 1, 3, out var mapping, out var error));
        Assert.Null(mapping);
        Assert.Equal("Each physical zone must use a different ARGB strip.", error);
    }

    [Theory]
    [InlineData(0, 2, 3)]
    [InlineData(1, 4, 3)]
    public void Invalid_channel_numbers_are_rejected(int front, int waterBlock, int internalZone)
    {
        Assert.False(ChannelMappingValidator.TryCreate(front, waterBlock, internalZone, out var mapping, out var error));
        Assert.Null(mapping);
        Assert.Equal("Select a valid ARGB strip for each physical zone.", error);
    }
}
