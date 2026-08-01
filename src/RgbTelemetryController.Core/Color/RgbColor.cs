namespace RgbTelemetryController.Core.Color;

public readonly record struct RgbColor(byte R, byte G, byte B)
{
    public static readonly RgbColor Black = new(0, 0, 0);
    public static readonly RgbColor DimPurple = new(64, 0, 64);

    public static RgbColor Lerp(RgbColor from, RgbColor to, double amount)
    {
        var t = Math.Clamp(amount, 0, 1);

        static byte Channel(byte a, byte b, double interpolationAmount) =>
            (byte)Math.Round(
                a + ((b - a) * interpolationAmount),
                MidpointRounding.AwayFromZero);

        return new(
            Channel(from.R, to.R, t),
            Channel(from.G, to.G, t),
            Channel(from.B, to.B, t));
    }
}

public readonly record struct GradientStop(double Value, RgbColor Color);
