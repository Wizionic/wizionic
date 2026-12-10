using App.Core.Tools;
using App.Shared.Services.Connectors;
using App.Shared.Services.Mcp;
using Microsoft.Extensions.AI;

namespace App.Shared.Services.Tools;

/// <summary>
/// Composes injectable tool modules with cached MCP + OAuth OpenAPI tools.
/// </summary>
public sealed class CompositeToolProvider : IToolProvider
{
    private readonly IEnumerable<IToolModule> _modules;
    private readonly McpToolSource _mcpSource;
    private readonly OpenApiConnectorToolSource? _openApiSource;
    private readonly BuiltinToolGate _gate;

    public CompositeToolProvider(
        IEnumerable<IToolModule> modules,
        McpToolSource mcpSource,
        BuiltinToolGate gate,
        OpenApiConnectorToolSource? openApiSource = null)
    {
        _modules = modules ?? throw new ArgumentNullException(nameof(modules));
        _mcpSource = mcpSource ?? throw new ArgumentNullException(nameof(mcpSource));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _openApiSource = openApiSource;
    }

    public IReadOnlyList<AITool> GetTools() => BuildToolList(null, includeMcp: true);

    public IReadOnlyList<AITool> GetToolsForModules(
        IEnumerable<string> moduleNames,
        bool includeMcp = true,
        IEnumerable<string>? pinnedToolIds = null)
    {
        var names = new HashSet<string>(moduleNames, StringComparer.OrdinalIgnoreCase);
        return BuildToolList(names, includeMcp, pinnedToolIds);
    }

    public IReadOnlyList<IToolModule> GetActiveModules() =>
        _modules.Where(m => m.IsAvailable && _gate.IsModuleEnabled(m.ModuleName)).ToList();

    private IReadOnlyList<AITool> BuildToolList(
        HashSet<string>? moduleFilter,
        bool includeMcp,
        IEnumerable<string>? pinnedToolIds = null)
    {
        var tools = new List<AITool>();
        var pinned = pinnedToolIds is null
            ? null
            : new HashSet<string>(pinnedToolIds, StringComparer.OrdinalIgnoreCase);

        foreach (var module in _modules)
        {
            if (!module.IsAvailable)
                continue;

            if (!_gate.IsModuleEnabled(module.ModuleName))
                continue;

            var inFilter = moduleFilter?.Contains(module.ModuleName) == true;

            HashSet<string>? pinnedFunctions = null;
            var modulePinned = false;
            if (pinned is not null)
            {
                foreach (var descriptor in BuiltinToolCatalog.ForModule(module.ModuleName))
                {
                    if (!pinned.Contains(descriptor.Id) || !_gate.IsToolEnabled(descriptor.Id))
                        continue;
                    if (descriptor.Functions.Count == 0)
                        modulePinned = true;
                    else
                        (pinnedFunctions ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase))
                            .UnionWith(descriptor.Functions);
                }
            }

            if (moduleFilter != null && !inFilter && !modulePinned
                && (pinnedFunctions is null || pinnedFunctions.Count == 0))
                continue;

            foreach (var tool in _gate.FilterTools(module.ModuleName, module.GetTools()))
            {
                if (inFilter || modulePinned)
                {
                    tools.Add(tool);
                    continue;
                }

                // Pinned at function level (Native): attach only the pinned functions.
                if (tool is AIFunction fn && pinnedFunctions?.Contains(fn.Name) == true)
                    tools.Add(tool);
            }
        }

        if (includeMcp)
        {
            tools.AddRange(_mcpSource.GetCurrentMcpTools());
            if (_openApiSource is not null)
                tools.AddRange(_openApiSource.GetCurrentTools());
        }
        return tools;
    }
}