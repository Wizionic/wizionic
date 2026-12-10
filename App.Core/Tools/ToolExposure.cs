namespace App.Core.Tools;

/// <summary>
/// How a built-in tool participates in chat. Stored per tool id on this device.
/// </summary>
public enum ToolExposure
{
    /// <summary>Hard gate: never attached, never offered to the router.</summary>
    Off = 0,

    /// <summary>Attached when the turn needs it (router / rules). The default.</summary>
    Auto = 1,

    /// <summary>Pinned: attached to every chat turn.</summary>
    Always = 2
}

/// <summary>
/// Default pins (Tier 0). Cheap, read-only capabilities that are worth their
/// schema cost on every turn, because missing one fails the whole answer.
/// Actuating modules (Home Assistant, Browser) are never pinned by default.
/// </summary>
public static class ToolExposureDefaults
{
    public static readonly IReadOnlyList<string> AlwaysPinned =
    [
        BuiltinToolCatalog.WebSearch,
        BuiltinToolCatalog.WebSummarize,
        BuiltinToolCatalog.Weather,
        BuiltinToolCatalog.Time,
        BuiltinToolCatalog.Calculator,
        BuiltinToolCatalog.SkillCreate
    ];

    public static string Label(ToolExposure exposure) => exposure switch
    {
        ToolExposure.Always => "Always",
        ToolExposure.Off => "Off",
        _ => "Auto"
    };
}
