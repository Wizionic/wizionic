using System.ComponentModel;
using Microsoft.Extensions.AI;

namespace App.Shared.Services.Tools;

/// <summary>
/// Tier 1 escalation. One callable stub ("load_tools") whose description is the short
/// index of every tool group that is enabled but not attached to this turn. The model
/// calls it instead of reporting that a capability does not exist.
/// </summary>
public static class ToolEscalationModule
{
    public const string ToolName = "load_tools";

    /// <param name="groups">Module name → one-line blurb. This is the only tool index sent every turn.</param>
    /// <param name="load">Installs the group's tools; returns the manifest shown to the model.</param>
    public static AIFunction Create(
        IReadOnlyList<KeyValuePair<string, string>> groups,
        Func<string, string> load)
    {
        var index = string.Join("; ", groups.Select(g => $"{g.Key} — {g.Value}"));
        var description =
            "Load a tool group that is not in your current tool list. Call this when the user asks for " +
            "something whose tool you cannot see, instead of saying the capability is unavailable or missing. " +
            "Groups: " + index + ".";

        return AIFunctionFactory.Create(
            ([Description("Group name exactly as listed in this tool's description, e.g. 'Notes'.")] string module)
                => load(module),
            ToolName,
            description,
            null);
    }
}
