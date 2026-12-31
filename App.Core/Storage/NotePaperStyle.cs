namespace App.Core.Storage;

/// <summary>Validates optional per-entry note paper colors and produces safe CSS variables.</summary>
public static class NotePaperStyle
{
    private const string DarkInk = "#1f2a37";
    private const string LightInk = "#f8fafc";

    /// <summary>Accepts #rgb or #rrggbb and returns a normalized #rrggbb value.</summary>
    public static string? NormalizeColor(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var text = value.Trim();
        if (text.Length == 4 && text[0] == '#' && text.Skip(1).All(Uri.IsHexDigit))
        {
            var expanded = string.Concat(text.Skip(1).Select(c => $"{c}{c}"));
            return $"#{expanded}".ToLowerInvariant();
        }

        if (text.Length == 7 && text[0] == '#' && text.Skip(1).All(Uri.IsHexDigit))
            return text.ToLowerInvariant();

        return null;
    }

    /// <summary>
    /// Returns CSS custom properties for a custom paper color. Empty means that the
    /// existing theme variables should continue to apply.
    /// </summary>
    public static string CssVariables(string? value)
    {
        var color = NormalizeColor(value);
        if (color is null)
            return "";

        var paper = Parse(color)!;
        var useDarkInk = UseDarkInk(paper);
        var ink = useDarkInk ? DarkInk : LightInk;
        var inkRgb = Parse(ink)!;
        var muted = Blend(paper, inkRgb, 0.45);
        var border = Blend(paper, inkRgb, 0.25);
        var paperMuted = Blend(paper, inkRgb, 0.08);
        var scheme = useDarkInk ? "light" : "dark";

        return $"--note-paper:{color};--note-ink:{ink};--note-paper-muted:{paperMuted};" +
               $"--note-border:{border};--note-muted:{muted};--note-color-scheme:{scheme};";
    }

    private static int[]? Parse(string color)
    {
        var normalized = NormalizeColor(color);
        if (normalized is null)
            return null;

        var hex = normalized[1..];
        return
        [
            Convert.ToInt32(hex[..2], 16),
            Convert.ToInt32(hex[2..4], 16),
            Convert.ToInt32(hex[4..6], 16)
        ];
    }

    private static bool UseDarkInk(int[] paper) =>
        Contrast(paper, Parse(DarkInk)!) >= Contrast(paper, Parse(LightInk)!);

    private static double Contrast(int[] a, int[] b)
    {
        var first = RelativeLuminance(a);
        var second = RelativeLuminance(b);
        return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
    }

    private static double RelativeLuminance(int[] rgb)
    {
        static double Linear(int value)
        {
            var channel = value / 255.0;
            return channel <= 0.03928 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linear(rgb[0]) + 0.7152 * Linear(rgb[1]) + 0.0722 * Linear(rgb[2]);
    }

    private static string Blend(int[] background, int[] ink, double inkRatio)
    {
        var channels = new int[3];
        for (var i = 0; i < 3; i++)
            channels[i] = (int)Math.Round(background[i] * (1 - inkRatio) + ink[i] * inkRatio);

        return $"#{channels[0]:x2}{channels[1]:x2}{channels[2]:x2}";
    }
}
