namespace App.Core.Tools;

/// <summary>
/// How much context room the selected model gives us. Large windows can afford the
/// pinned tool set, so the routing model is not worth a serial round trip; small
/// windows need the router to keep the prompt lean.
/// </summary>
public enum ToolExposureTier
{
    /// <summary>Small window: router classifies, pins are limited.</summary>
    Tight = 0,

    /// <summary>Large window: rules + pins + on-demand loading; the router is skipped.</summary>
    Roomy = 1
}

public static class ToolExposureTierPolicy
{
    /// <summary>Selected model context size at or above this is <see cref="ToolExposureTier.Roomy"/>.</summary>
    public const int RoomyMinContext = 32768;

    /// <summary>Pinned tools are attached at or above this context size.</summary>
    public const int PinnedMinContext = 16384;

    /// <summary>
    /// The model's resolved context window is the primary signal. An unknown window
    /// resolves to the 8k default, which correctly lands on <see cref="ToolExposureTier.Tight"/>
    /// — device RAM is not consulted (browser-reported memory is unreliable and clamped).
    /// </summary>
    public static ToolExposureTier ForContext(int contextSize) =>
        contextSize >= RoomyMinContext ? ToolExposureTier.Roomy : ToolExposureTier.Tight;

    public static string Label(ToolExposureTier tier) =>
        tier == ToolExposureTier.Roomy ? "Roomy" : "Tight";

    public static string FormatContext(int contextSize) =>
        contextSize >= 1_000_000
            ? $"{contextSize / 1_000_000}M"
            : contextSize >= 1024 ? $"{contextSize / 1024}k" : contextSize.ToString();
}
