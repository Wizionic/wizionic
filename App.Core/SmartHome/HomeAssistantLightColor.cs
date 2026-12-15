namespace App.Core.SmartHome;

/// <summary>
/// A light colour resolved from what the user asked for: vivid colours become RGB, white
/// tones become a colour temperature (RGB white renders as a warm white on bulbs such as
/// LIFX), and names Home Assistant knows go out as <c>color_name</c>.
/// </summary>
public sealed record HaLightColor(int[]? RgbColor, int? ColorTempKelvin, string? ColorName, string? Token);

public static class HomeAssistantLightColor
{
    public const int MinKelvin = 1500;
    public const int MaxKelvin = 9000;

    // White tones are temperatures, not RGB: "white" as 255,255,255 came back as ~3500 K warm on LIFX.
    private static readonly Dictionary<string, int> WhiteTones = new(StringComparer.OrdinalIgnoreCase)
    {
        ["white"] = 4000,
        ["soft white"] = 3200,
        ["warm white"] = 2700,
        ["cool white"] = 5000,
        ["daylight"] = 5500
    };

    /// <summary>
    /// Maps a requested colour / colour temperature onto the service payload. Returns null
    /// when nothing was requested or the colour is not one we can map (so an arbitrary
    /// parameter is never invented). The token is what the trace and confirmation report.
    /// </summary>
    public static HaLightColor? Resolve(string? color, int? colorTempKelvin)
    {
        if (colorTempKelvin is int kelvin)
        {
            var k = Math.Clamp(kelvin, MinKelvin, MaxKelvin);
            return new HaLightColor(null, k, null, $"{k}K");
        }

        if (string.IsNullOrWhiteSpace(color))
            return null;

        var token = color.Trim();
        var lower = token.ToLowerInvariant();

        if (WhiteTones.TryGetValue(lower, out var whiteKelvin))
            return new HaLightColor(null, whiteKelvin, null, $"{token} ({whiteKelvin}K)");

        if (HomeAssistantColor.TryParse(token, out var rgb))
            return new HaLightColor(rgb, null, null, token);

        if (HomeAssistantColor.KnownNames.Any(n => n.Equals(lower, StringComparison.OrdinalIgnoreCase)))
            return new HaLightColor(null, null, lower, token);

        return null;
    }

    /// <summary>Applies a resolved colour to a light.turn_on service payload.</summary>
    public static void Apply(HaLightColor color, Dictionary<string, object?> serviceData)
    {
        if (color.RgbColor is not null)
            serviceData["rgb_color"] = color.RgbColor;
        else if (color.ColorTempKelvin is int kelvin)
            serviceData["color_temp_kelvin"] = kelvin;
        else if (!string.IsNullOrWhiteSpace(color.ColorName))
            serviceData["color_name"] = color.ColorName;
    }
}
