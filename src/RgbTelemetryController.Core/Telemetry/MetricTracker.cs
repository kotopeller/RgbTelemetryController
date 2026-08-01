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
    private readonly double _minimumValue;
    private readonly double _maximumValue;
    private double? _lastValue;
    private DateTimeOffset? _lastValidTimestamp;
    private double? _recoveryValue;
    private DateTimeOffset? _recoveryTimestamp;
    private int _consecutiveValidSamples;
    private bool _requiresRecovery;

    public MetricTracker(TimeSpan timeConstant, TimeSpan holdDuration, int recoverySampleCount)
        : this(timeConstant, holdDuration, recoverySampleCount, double.MinValue, double.MaxValue)
    {
    }

    public MetricTracker(
        TimeSpan timeConstant,
        TimeSpan holdDuration,
        int recoverySampleCount,
        double minimumValue,
        double maximumValue)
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

        if (!double.IsFinite(minimumValue) || !double.IsFinite(maximumValue) || minimumValue > maximumValue)
        {
            throw new ArgumentOutOfRangeException(nameof(minimumValue));
        }

        _timeConstant = timeConstant;
        _holdDuration = holdDuration;
        _recoverySampleCount = recoverySampleCount;
        _minimumValue = minimumValue;
        _maximumValue = maximumValue;
    }

    public TrackedMetric Update(double? value, DateTimeOffset timestamp, bool critical)
    {
        if (!IsAdmissible(value))
        {
            return HandleMissing(timestamp);
        }

        if (_requiresRecovery)
        {
            UpdateRecoveryValue(value.GetValueOrDefault(), timestamp, critical);
            _consecutiveValidSamples++;
            if (_consecutiveValidSamples < _recoverySampleCount)
            {
                return new TrackedMetric(null, MetricStatus.Missing);
            }

            _lastValue = _recoveryValue;
            _lastValidTimestamp = _recoveryTimestamp;
            _recoveryValue = null;
            _recoveryTimestamp = null;
            _requiresRecovery = false;
            _consecutiveValidSamples = 0;
            return new TrackedMetric(_lastValue, MetricStatus.Valid);
        }

        var rawValue = value.GetValueOrDefault();
        _lastValue = critical || _lastValue is null || _lastValidTimestamp is null
            ? rawValue
            : Smooth(_lastValue.Value, rawValue, timestamp - _lastValidTimestamp.Value);
        _lastValidTimestamp = timestamp;
        return new TrackedMetric(_lastValue, MetricStatus.Valid);
    }

    private TrackedMetric HandleMissing(DateTimeOffset timestamp)
    {
        _consecutiveValidSamples = 0;

        if (_requiresRecovery)
        {
            _recoveryValue = null;
            _recoveryTimestamp = null;
            return new TrackedMetric(null, MetricStatus.Missing);
        }

        var elapsed = _lastValidTimestamp is null
            ? TimeSpan.Zero
            : timestamp - _lastValidTimestamp.Value;
        if (_lastValue is not null
            && _lastValidTimestamp is not null
            && elapsed > TimeSpan.Zero
            && elapsed <= _holdDuration)
        {
            return new TrackedMetric(_lastValue, MetricStatus.Held);
        }

        _requiresRecovery = true;
        return new TrackedMetric(null, MetricStatus.Missing);
    }

    private void UpdateRecoveryValue(double rawValue, DateTimeOffset timestamp, bool critical)
    {
        _recoveryValue = critical || _recoveryValue is null || _recoveryTimestamp is null
            ? rawValue
            : Smooth(_recoveryValue.Value, rawValue, timestamp - _recoveryTimestamp.Value);
        _recoveryTimestamp = timestamp;
    }

    private double Smooth(double previousValue, double rawValue, TimeSpan elapsed)
    {
        if (elapsed <= TimeSpan.Zero)
        {
            return rawValue;
        }

        var alpha = 1 - Math.Exp(-elapsed.TotalSeconds / _timeConstant.TotalSeconds);
        var smoothed = previousValue + (alpha * (rawValue - previousValue));
        return double.IsFinite(smoothed) ? smoothed : rawValue;
    }

    private bool IsAdmissible(double? value) =>
        value is double numericValue &&
        double.IsFinite(numericValue) &&
        numericValue >= _minimumValue &&
        numericValue <= _maximumValue;
}
