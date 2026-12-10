using Microsoft.Extensions.AI;

namespace App.Shared.Services.Tools;

/// <summary>
/// Registry of AIFunction tools available to models.
/// </summary>
public interface IToolProvider
{
    IReadOnlyList<AITool> GetTools();

    /// <param name="includeMcp">When false, skips user-enabled MCP tools (faster pure utility turns).</param>
    /// <param name="pinnedToolIds">
    /// Built-in catalog ids the user pinned to every turn (Tier 0). Function-level pins
    /// (Native) attach only those functions; module-level pins attach the whole module.
    /// </param>
    IReadOnlyList<AITool> GetToolsForModules(
        IEnumerable<string> moduleNames,
        bool includeMcp = true,
        IEnumerable<string>? pinnedToolIds = null);

    IReadOnlyList<IToolModule> GetActiveModules();
}
