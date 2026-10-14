using RgbTelemetryController.App.Lighting;
using RgbTelemetryController.App.Lighting.Aura;
using RgbTelemetryController.Core.Color;
using RgbTelemetryController.Core.Configuration;
using RgbTelemetryController.Core.Lighting;

namespace RgbTelemetryController.App.Tests.Lighting;

public sealed class DirectLightingBackendTests
{
    private static readonly ChannelMapping Mapping =
        new(ArgbChannel.Strip3, ArgbChannel.Strip2, ArgbChannel.Strip1);

    [Fact]
    public async Task Acquire_hands_the_strips_over_before_any_colour_is_written()
    {
        var transport = new FakeAuraUsbTransport();
        await using var backend = new DirectLightingBackend(() => transport);

        await backend.AcquireAsync(CancellationToken.None);

        Assert.DoesNotContain(transport.Written, report => report[1] == 0x40);
        Assert.Contains(transport.Written, report => report[1] == 0x38 && report[2] == 0x00);
        Assert.Contains(transport.Written, report => report[1] == 0x35 && report[5] == AuraReports.DirectMode);
    }

    [Fact]
    public async Task Acquiring_twice_does_not_repeat_the_hand_over()
    {
        var transport = new FakeAuraUsbTransport();
        await using var backend = new DirectLightingBackend(() => transport);
        await backend.AcquireAsync(CancellationToken.None);
        var afterFirst = transport.Written.Count;

        await backend.AcquireAsync(CancellationToken.None);

        // Re-selecting direct mode blanks whatever is already lit, so it must happen once.
        Assert.Equal(afterFirst, transport.Written.Count);
    }

    [Fact]
    public async Task Disposing_releases_the_transport()
    {
        var transport = new FakeAuraUsbTransport();
        var backend = new DirectLightingBackend(() => transport);
        await backend.AcquireAsync(CancellationToken.None);

        await backend.DisposeAsync();

        Assert.True(transport.Disposed);
    }

    [Fact]
    public async Task Acquiring_after_a_release_starts_over_on_a_fresh_handle_and_card()
    {
        var transports = new List<FakeAuraUsbTransport>();
        var cards = new List<FakeGpuLightingZone>();
        var backend = new DirectLightingBackend(
            () =>
            {
                var transport = new FakeAuraUsbTransport();
                transports.Add(transport);
                return transport;
            },
            () =>
            {
                var card = new FakeGpuLightingZone();
                cards.Add(card);
                return card;
            });
        await backend.AcquireAsync(CancellationToken.None);

        await backend.ReleaseAsync(CancellationToken.None);
        await backend.AcquireAsync(CancellationToken.None);

        Assert.Equal(2, transports.Count);
        Assert.True(transports[0].Disposed);
        Assert.Contains(transports[1].Written, report => report[1] == 0x35 && report[5] == AuraReports.DirectMode);
        Assert.Equal(2, cards.Count);
        Assert.True(cards[0].Disposed);
    }

    [Fact]
    public async Task Each_zone_colour_goes_to_the_channel_it_is_mapped_to()
    {
        var transport = new FakeAuraUsbTransport();
        await using var backend = new DirectLightingBackend(() => transport);
        await backend.AcquireAsync(CancellationToken.None);
        transport.Written.Clear();

        var frame = new LightingFrame(
            new RgbColor(11, 12, 13),
            new RgbColor(21, 22, 23),
            new RgbColor(31, 32, 33),
            RgbColor.Black,
            new RgbColor(9, 8, 7));
        await backend.ApplyAsync(frame, Mapping, CancellationToken.None);

        var colors = ChannelColors(transport);

        // Mapping is Front=Strip3, WaterBlock=Strip2, Internal=Strip1, and the controller
        // numbers its channels from zero, so a swapped zone would be caught here.
        Assert.Equal(new RgbColor(11, 12, 13), colors[2]);
        Assert.Equal(new RgbColor(21, 22, 23), colors[1]);
        Assert.Equal(new RgbColor(31, 32, 33), colors[0]);
        Assert.Equal(new RgbColor(9, 8, 7), colors[4]);
    }

    [Fact]
    public async Task A_header_is_written_over_its_whole_length_and_latched_once()
    {
        var transport = new FakeAuraUsbTransport();
        await using var backend = new DirectLightingBackend(() => transport);
        await backend.AcquireAsync(CancellationToken.None);
        transport.Written.Clear();

        await backend.ApplyAsync(
            new LightingFrame(RgbColor.Red, RgbColor.Red, RgbColor.Red, RgbColor.Red, RgbColor.Red),
            Mapping,
            CancellationToken.None);

        var header = transport.Written
            .Where(report => report[1] == 0x40 && (report[2] & ~AuraReports.LastChunkFlag) == 2)
            .ToArray();

        Assert.Equal(6, header.Length);
        Assert.Equal([0, 20, 40, 60, 80, 100], header.Select(report => (int)report[3]));
        Assert.Single(header, report => (report[2] & AuraReports.LastChunkFlag) != 0);
        Assert.Equal(AuraReports.LastChunkFlag | 2, header[^1][2]);
    }

    [Fact]
    public async Task Identify_paints_the_headers_red_green_blue()
    {
        var transport = new FakeAuraUsbTransport();
        await using var backend = new DirectLightingBackend(() => transport);
        await backend.AcquireAsync(CancellationToken.None);
        transport.Written.Clear();

        await backend.IdentifyAsync(CancellationToken.None);

        var colors = ChannelColors(transport);
        Assert.Equal(RgbColor.Red, colors[0]);
        Assert.Equal(RgbColor.Green, colors[1]);
        Assert.Equal(RgbColor.Blue, colors[2]);
    }

    [Fact]
    public async Task Blackout_clears_every_channel_including_the_mainboard()
    {
        var transport = new FakeAuraUsbTransport();
        await using var backend = new DirectLightingBackend(() => transport);
        await backend.AcquireAsync(CancellationToken.None);
        transport.Written.Clear();

        await backend.BlackoutAsync(CancellationToken.None);

        var colors = ChannelColors(transport);
        Assert.Equal([0, 1, 2, 4], colors.Keys.Order());
        Assert.All(colors.Values, color => Assert.Equal(RgbColor.Black, color));
    }

    [Fact]
    public async Task The_gpu_colour_reaches_the_card_and_the_card_is_cleared_on_blackout()
    {
        var transport = new FakeAuraUsbTransport();
        var gpu = new FakeGpuLightingZone();
        var backend = new DirectLightingBackend(() => transport, () => gpu);
        await backend.AcquireAsync(CancellationToken.None);

        await backend.ApplyAsync(
            new LightingFrame(RgbColor.Black, RgbColor.Black, RgbColor.Black, new RgbColor(4, 5, 6), RgbColor.Black),
            Mapping,
            CancellationToken.None);
        await backend.BlackoutAsync(CancellationToken.None);
        await backend.DisposeAsync();

        Assert.Equal([new RgbColor(4, 5, 6), RgbColor.Black], gpu.Written);
        Assert.True(gpu.Disposed);
    }

    [Fact]
    public async Task A_machine_without_the_card_library_still_drives_the_board()
    {
        var transport = new FakeAuraUsbTransport();
        await using var backend = new DirectLightingBackend(() => transport, () => null);
        await backend.AcquireAsync(CancellationToken.None);
        transport.Written.Clear();

        await backend.ApplyAsync(
            new LightingFrame(RgbColor.Red, RgbColor.Red, RgbColor.Red, RgbColor.Red, RgbColor.Red),
            Mapping,
            CancellationToken.None);

        Assert.Contains(transport.Written, report => report[1] == 0x40);
    }

    [Fact]
    public async Task Enumerate_reports_the_mainboard_and_three_headers()
    {
        var transport = new FakeAuraUsbTransport();
        await using var backend = new DirectLightingBackend(() => transport);
        await backend.AcquireAsync(CancellationToken.None);

        var devices = await backend.EnumerateAsync(CancellationToken.None);

        Assert.Equal(["Mainboard", "Header 1", "Header 2", "Header 3"], devices.Select(device => device.Name));
    }

    /// <summary>The first colour written to each channel, keyed by the channel number.</summary>
    private static Dictionary<int, RgbColor> ChannelColors(FakeAuraUsbTransport transport)
    {
        var colors = new Dictionary<int, RgbColor>();
        foreach (var report in transport.Written.Where(report => report[1] == 0x40))
        {
            var channel = report[2] & ~AuraReports.LastChunkFlag;
            var offset = AuraReports.ColorOffset;
            _ = colors.TryAdd(channel, new RgbColor(report[offset], report[offset + 1], report[offset + 2]));
        }

        return colors;
    }
}
