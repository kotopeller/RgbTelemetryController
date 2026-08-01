namespace RgbTelemetryController.Core.Telemetry;

public enum MetricStatus
{
    Valid,
    Held,
    Missing
}

public readonly record struct TrackedMetric(double? Value, MetricStatus Status);

public sealed class MetricTracker
{
    private readonly TimeSpan _timeConstant;
    private readonly TimeSpan _holdDuration;
    private readonly int _recoverySampleCount;
    private double? _lastValue;
    private DateTimeOffset? _lastValidTimestamp;
    private int _consecutiveValidSamples;
    private bool _requiresRecovery = true;

    public MetricTracker(TimeSpan timeConstant, TimeSpan holdDuration, int recoverySampleCount)
    {
        if (timeConstant <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeConstant));
        }

        if (holdDuration < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(holdDuration));
        }

        if (recoverySampleCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(recoverySampleCount));
        }

        _timeConstant = timeConstant;
        _holdDuration = holdDuration;
        _recoverySampleCount = recoverySampleCount;
    }

    public TrackedMetric Update(double? value, DateTimeOffset timestamp, bool critical)
    {
        if (!IsFinite(value))
        {
            return HandleMissing(timestamp);
        }

        var rawValue = value.GetValueOrDefault();
        _lastValue = critical || _lastValue is null || _lastValidTimestamp is null
            ? rawValue
            : Smooth(_lastValue.Value, rawValue, timestamp - _lastValidTimestamp.Value);
        _lastValidTimestamp = timestamp;

        if (_requiresRecovery)
        {
            _consecutiveValidSamples++;
            if (_consecutiveValidSamples < _recoverySampleCount)
            {
                return new TrackedMetric(null, MetricStatus.Missing);
            }
        }

        _requiresRecovery = false;
        _consecutiveValidSamples = 0;
        return new TrackedMetric(_lastValue, MetricStatus.Valid);
    }

    private TrackedMetric HandleMissing(DateTimeOffset timestamp)
    {
        _consecutiveValidSamples = 0;

        if (_lastValue is not null && _lastValidTimestamp is not null && timestamp - _lastValidTimestamp <= _holdDuration)
        {
            return new TrackedMetric(_lastValue, MetricStatus.Held);
        }

        _requiresRecovery = true;
        return new TrackedMetric(null, MetricStatus.Missing);
    }

    private double Smooth(double previousValue, double rawValue, TimeSpan elapsed)
    {
        var alpha = 1 - Math.Exp(-elapsed.TotalSeconds / _timeConstant.TotalSeconds);
        return previousValue + (alpha * (rawValue - previousValue));
    }

    private static bool IsFinite(double? value) => value is double numericValue && double.IsFinite(numericValue);
}
