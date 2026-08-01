using RgbTelemetryController.Core.Configuration;

namespace RgbTelemetryController.App.Tray;

public static class ChannelMappingValidator
{
    private const string DuplicateError = "Each physical zone must use a different ARGB strip.";
    private const string InvalidError = "Select a valid ARGB strip for each physical zone.";

    public static bool TryCreate(
        int front,
        int waterBlock,
        int internalZone,
        out ChannelMapping? mapping,
        out string? error)
    {
        int[] values = [front, waterBlock, internalZone];
        if (values.Any(value => !Enum.IsDefined((ArgbChannel)value)))
        {
            mapping = null;
            error = InvalidError;
            return false;
        }

        if (values.Distinct().Count() != values.Length)
        {
            mapping = null;
            error = DuplicateError;
            return false;
        }

        mapping = new((ArgbChannel)front, (ArgbChannel)waterBlock, (ArgbChannel)internalZone);
        error = null;
        return true;
    }
}
