namespace RgbTelemetryController.Core.Color;

public readonly record struct RgbColor(byte R, byte G, byte B)
{
    public static readonly RgbColor Black = new(0, 0, 0);
    public static readonly RgbColor DimPurple = new(64, 0, 64);
    public static readonly RgbColor Red = new(255, 0, 0);
    public static readonly RgbColor Green = new(0, 255, 0);
    public static readonly RgbColor Blue = new(0, 0, 255);
    public static readonly RgbColor Yellow = new(255, 255, 0);

    /// <summary>The same hue at a fraction of the output, for the brightness setting.</summary>
    public RgbColor Scale(int percent)
    {
        var factor = Math.Clamp(percent, 0, 100) / 100d;

        static byte Channel(byte value, double factor) =>
            (byte)Math.Round(value * factor, MidpointRounding.AwayFromZero);

        return new(Channel(R, factor), Channel(G, factor), Channel(B, factor));
    }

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
