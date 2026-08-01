using RgbTelemetryController.Core.Telemetry;

namespace RgbTelemetryController.Core.Tests.Telemetry;

public sealed class MetricTrackerTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-08-01T12:00:00Z");

    [Fact]
    public void Missing_value_is_held_through_the_ten_second_boundary_then_marked_missing()
    {
        var tracker = CreateTracker();
        tracker.Update(40, Start, false);

        Assert.Equal(MetricStatus.Held, tracker.Update(null, Start.AddSeconds(10), false).Status);
        Assert.Equal(MetricStatus.Missing, tracker.Update(null, Start.AddSeconds(11), false).Status);
    }

    [Fact]
    public void Recovery_requires_two_valid_samples()
    {
        var tracker = CreateTracker();
        tracker.Update(null, Start, false);
        tracker.Update(null, Start.AddSeconds(11), false);

        Assert.Equal(MetricStatus.Missing, tracker.Update(50, Start.AddSeconds(12), false).Status);
        Assert.Equal(MetricStatus.Valid, tracker.Update(50, Start.AddSeconds(13), false).Status);
    }

    [Fact]
    public void Recovery_valid_samples_must_be_consecutive()
    {
        var tracker = CreateTracker();
        tracker.Update(null, Start, false);
        tracker.Update(null, Start.AddSeconds(11), false);
        tracker.Update(50, Start.AddSeconds(12), false);
        tracker.Update(null, Start.AddSeconds(13), false);

        Assert.Equal(MetricStatus.Missing, tracker.Update(50, Start.AddSeconds(14), false).Status);
        Assert.Equal(MetricStatus.Valid, tracker.Update(50, Start.AddSeconds(15), false).Status);
    }

    [Fact]
    public void Missing_value_during_recovery_stays_missing_without_exposing_the_candidate()
    {
        var tracker = CreateTracker();
        tracker.Update(40, Start, false);
        tracker.Update(null, Start.AddSeconds(11), false);
        Assert.Equal(MetricStatus.Missing, tracker.Update(50, Start.AddSeconds(12), false).Status);

        var result = tracker.Update(null, Start.AddSeconds(13), false);

        Assert.Equal(MetricStatus.Missing, result.Status);
        Assert.Null(result.Value);
    }

    [Fact]
    public void Critical_sample_bypasses_smoothing()
    {
        var tracker = CreateTracker();
        tracker.Update(20, Start, false);

        Assert.Equal(90, tracker.Update(90, Start.AddSeconds(1), true).Value);
    }

    [Fact]
    public void Normal_sample_uses_exponential_moving_average()
    {
        var tracker = CreateTracker();
        tracker.Update(20, Start, false);

        var result = tracker.Update(80, Start.AddSeconds(1), false);

        Assert.Equal(49.19497285804448, result.Value!.Value, 12);
    }

    [Fact]
    public void One_second_timestamp_rollback_resets_smoothing_to_the_raw_sample()
    {
        var tracker = CreateTracker();
        tracker.Update(20, Start, false);

        var result = tracker.Update(80, Start.AddSeconds(-1), false);

        Assert.Equal(MetricStatus.Valid, result.Status);
        Assert.Equal(80, result.Value);
        Assert.True(double.IsFinite(result.Value!.Value));
    }

    [Fact]
    public void Large_timestamp_rollback_does_not_extend_the_missing_value_hold_window()
    {
        var tracker = CreateTracker();
        tracker.Update(40, Start, false);

        var result = tracker.Update(null, Start.AddDays(-30), false);

        Assert.Equal(MetricStatus.Missing, result.Status);
        Assert.Null(result.Value);
    }

    [Fact]
    public void Extreme_finite_samples_never_create_a_non_finite_smoothed_value()
    {
        var tracker = CreateTracker();
        tracker.Update(-double.MaxValue, Start, false);

        var result = tracker.Update(double.MaxValue, Start.AddSeconds(1), false);

        Assert.Equal(MetricStatus.Valid, result.Status);
        Assert.True(double.IsFinite(result.Value!.Value));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Non_finite_values_follow_the_missing_value_path(double value)
    {
        var tracker = CreateTracker();
        tracker.Update(40, Start, false);

        var result = tracker.Update(value, Start.AddSeconds(11), false);

        Assert.Equal(MetricStatus.Missing, result.Status);
        Assert.Null(result.Value);
    }

    [Fact]
    public void Out_of_range_value_follows_the_missing_value_path()
    {
        var tracker = new MetricTracker(
            TimeSpan.FromSeconds(1.5),
            TimeSpan.FromSeconds(10),
            2,
            TelemetryMetricRanges.MinimumLoadPercent,
            TelemetryMetricRanges.MaximumLoadPercent);
        tracker.Update(40, Start, false);

        var result = tracker.Update(101, Start.AddSeconds(11), false);

        Assert.Equal(MetricStatus.Missing, result.Status);
        Assert.Null(result.Value);
    }

    [Theory]
    [InlineData(double.NaN, 100)]
    [InlineData(0, double.PositiveInfinity)]
    [InlineData(100, 0)]
    public void Constructor_rejects_invalid_admissible_ranges(double minimumValue, double maximumValue) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new MetricTracker(
            TimeSpan.FromSeconds(1.5),
            TimeSpan.FromSeconds(10),
            2,
            minimumValue,
            maximumValue));

    private static MetricTracker CreateTracker() =>
        new(TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(10), 2);
}
