namespace RgbTelemetryController.Core.Color;

public sealed class PiecewiseGradient
{
    private readonly GradientStop[] stops;

    public PiecewiseGradient(IReadOnlyList<GradientStop> stops)
    {
        ArgumentNullException.ThrowIfNull(stops);

        if (stops.Count < 2)
        {
            throw new ArgumentException("A gradient requires at least two stops.", nameof(stops));
        }

        this.stops = stops.ToArray();

        for (var index = 0; index < this.stops.Length; index++)
        {
            if (!double.IsFinite(this.stops[index].Value))
            {
                throw new ArgumentException("Gradient stop values must be finite.", nameof(stops));
            }

            if (index > 0 && this.stops[index - 1].Value >= this.stops[index].Value)
            {
                throw new ArgumentException("Gradient stop values must be strictly increasing.", nameof(stops));
            }
        }
    }

    public RgbColor Map(double value)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentException("Gradient input values must be finite.", nameof(value));
        }

        if (value <= stops[0].Value)
        {
            return stops[0].Color;
        }

        if (value >= stops[^1].Value)
        {
            return stops[^1].Color;
        }

        for (var index = 1; index < stops.Length; index++)
        {
            var upperStop = stops[index];
            if (value <= upperStop.Value)
            {
                var lowerStop = stops[index - 1];
                var amount = (value - lowerStop.Value) / (upperStop.Value - lowerStop.Value);
                return RgbColor.Lerp(lowerStop.Color, upperStop.Color, amount);
            }
        }

        throw new InvalidOperationException("The gradient does not contain a matching segment.");
    }
}
