using RgbTelemetryController.App.Sensors;

namespace RgbTelemetryController.App.Tests.Sensors;

public sealed class MissingGpuRetryTests
{
    [Fact]
    public void A_present_card_never_costs_a_re_enumeration()
    {
        var retry = new MissingGpuRetry();

        Assert.All(Enumerable.Range(0, 100), _ => Assert.False(retry.ShouldReopen(gpuPresent: true)));
    }

    [Fact]
    public void A_missing_card_is_retried_at_intervals_rather_than_every_read()
    {
        var retry = new MissingGpuRetry();

        var attempts = Enumerable.Range(0, 30).Count(_ => retry.ShouldReopen(gpuPresent: false));

        Assert.Equal(3, attempts);
    }

    [Fact]
    public void Retrying_gives_up_so_a_machine_without_a_card_stops_paying()
    {
        var retry = new MissingGpuRetry();

        var attempts = Enumerable.Range(0, 1000).Count(_ => retry.ShouldReopen(gpuPresent: false));

        Assert.Equal(6, attempts);
    }

    [Fact]
    public void A_card_that_turns_up_late_resets_the_countdown()
    {
        var retry = new MissingGpuRetry();
        for (var read = 0; read < 15; read++)
        {
            _ = retry.ShouldReopen(gpuPresent: false);
        }

        _ = retry.ShouldReopen(gpuPresent: true);

        // The counter restarted, so the next attempt is a full interval away, not five reads.
        var attempts = Enumerable.Range(0, 9).Count(_ => retry.ShouldReopen(gpuPresent: false));
        Assert.Equal(0, attempts);
    }
}
