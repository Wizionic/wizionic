using System.Globalization;
using System.Text;
using App.Core.Tools;

namespace App.Core.Chat;

/// <summary>
/// Facts the chat model can know about itself for this turn: the selected model and
/// provider, context/tool setup, and capabilities. Built from the same decisions the
/// chat trace shows; post-response timings and raw trace lines are deliberately excluded.
/// </summary>
public sealed record RuntimeFactsPromptInput(
    string ModelLabel,
    string ModelId,
    string ProviderName,
    int ContextWindow,
    ToolExposureTier? ExposureTier = null,
    string? RouterSummary = null,
    int? PinnedToolCount = null,
    int? RecentTurnCount = null,
    string? RouteSummary = null,
    bool SupportsToolCalling = false,
    bool SupportsVision = false,
    bool IsOmniCollection = false,
    string? KnowledgeCutoff = null,
    IReadOnlyList<string>? AttachedTools = null,
    IReadOnlyList<string>? LoadableGroups = null);

public static class RuntimeFactsPrompt
{
    public const int MaxChars = 1_600;

    public static string Build(RuntimeFactsPromptInput facts)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Runtime facts (this turn)");
        sb.AppendLine("- App: Wizionic.");

        var label = Normalize(facts.ModelLabel) ?? Normalize(facts.ModelId) ?? "unknown model";
        var id = Normalize(facts.ModelId);
        sb.Append("- Chat model: ").Append(label);
        if (id is not null && !id.Equals(label, StringComparison.OrdinalIgnoreCase))
            sb.Append(" (").Append(id).Append(')');
        var provider = Normalize(facts.ProviderName);
        if (provider is not null)
            sb.Append(" · provider ").Append(provider);
        sb.AppendLine(".");

        var context = new List<string>();
        if (facts.ContextWindow > 0)
            context.Add($"{facts.ContextWindow.ToString("N0", CultureInfo.InvariantCulture)} tokens");
        if (facts.ExposureTier is { } tier)
            context.Add($"{ToolExposureTierPolicy.Label(tier)} tier");
        if (Normalize(facts.RouterSummary) is { } router)
            context.Add($"tool router {router}");
        if (facts.PinnedToolCount is { } pins)
            context.Add($"{pins} pinned");
        if (facts.RecentTurnCount is { } recent)
            context.Add($"{recent} recent turns considered for routing");
        if (context.Count > 0)
            sb.AppendLine("- Context: " + string.Join("; ", context) + ".");

        if (Normalize(facts.RouteSummary) is { } route)
            sb.AppendLine("- Tool selection: " + route + ".");

        var attached = CleanNames(facts.AttachedTools);
        var loadable = CleanNames(facts.LoadableGroups);

        if (facts.IsOmniCollection)
            sb.AppendLine("- Tool mode: Lemonade Omni collection uses server-side tools; client tools are disabled.");
        else if (!facts.SupportsToolCalling)
            sb.AppendLine("- Tool calling: unavailable for this model.");

        if (!facts.IsOmniCollection)
        {
            sb.Append("- Tools attached (").Append(attached.Count).Append("): ")
                .AppendLine(attached.Count == 0 ? "none." : FormatNames(attached) + ".");
            if (loadable.Count > 0)
                sb.Append("- Tool groups loadable on demand: ").AppendLine(FormatNames(loadable) + ".");
        }

        if (facts.SupportsVision)
            sb.AppendLine("- Vision: enabled.");
        else
            sb.AppendLine("- Vision: not available.");

        if (Normalize(facts.KnowledgeCutoff) is { } cutoff)
            sb.AppendLine("- Knowledge cutoff: " + cutoff + ".");

        var text = sb.ToString().TrimEnd();
        if (text.Length <= MaxChars)
            return text;

        const string shortened = "\n- (Runtime facts shortened to fit.)";
        return text[..(MaxChars - shortened.Length)].TrimEnd() + shortened;
    }

    private static List<string> CleanNames(IReadOnlyList<string>? names)
    {
        var result = new List<string>();
        if (names is null)
            return result;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in names)
        {
            var name = Normalize(raw);
            if (name is not null && seen.Add(name))
                result.Add(name);
        }
        return result;
    }

    private static string FormatNames(IReadOnlyList<string> names, int maxNames = 24, int maxChars = 420)
    {
        if (names.Count == 0)
            return "none";

        var kept = new List<string>();
        var used = 0;
        foreach (var name in names)
        {
            if (kept.Count >= maxNames)
                break;
            if (kept.Count > 0 && used + name.Length + 2 > maxChars)
                break;
            kept.Add(name);
            used += name.Length + 2;
        }

        var text = string.Join(", ", kept);
        var remaining = names.Count - kept.Count;
        return remaining > 0 ? $"{text} (+{remaining} more)" : text;
    }

    private static string? Normalize(string? value)
    {
        var trimmed = (value ?? "").Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }
}
