using App.Core.Chat;
using App.Core.Storage;
using App.Core.Tools;

namespace Wizionic.Tests;

public class RuntimeFactsPromptTests
{
    [Fact]
    public void Includes_current_model_context_tools_and_capabilities()
    {
        var text = RuntimeFactsPrompt.Build(new RuntimeFactsPromptInput(
            ModelLabel: "Nemotron Cascade 30B",
            ModelId: "lemonade/Nemotron-Cascade-3-30B",
            ProviderName: "Lemonade",
            ContextWindow: 1_048_576,
            ExposureTier: ToolExposureTier.Roomy,
            RouterSummary: "skipped",
            PinnedToolCount: 6,
            RecentTurnCount: 4,
            RouteSummary: "Roomy→Rules → ToolAssistedChat → Notes [Notes]",
            SupportsToolCalling: true,
            SupportsVision: true,
            KnowledgeCutoff: "2025-06",
            AttachedTools: ["search_web", "list_notebooks", "search_web"],
            LoadableGroups: ["Calendar", "MCP"]));

        Assert.Contains("# Runtime facts (this turn)", text);
        Assert.Contains("App: Wizionic.", text);
        Assert.Contains("Chat model: Nemotron Cascade 30B (lemonade/Nemotron-Cascade-3-30B) · provider Lemonade.", text);
        Assert.Contains("1,048,576 tokens; Roomy tier; tool router skipped; 6 pinned; 4 recent turns considered for routing.", text);
        Assert.Contains("Tool selection: Roomy→Rules → ToolAssistedChat → Notes [Notes].", text);
        Assert.Contains("Tools attached (2): search_web, list_notebooks.", text);
        Assert.Contains("Tool groups loadable on demand: Calendar, MCP.", text);
        Assert.Contains("Vision: enabled.", text);
        Assert.Contains("Knowledge cutoff: 2025-06.", text);
        Assert.DoesNotContain("TTFT", text);
        Assert.DoesNotContain("tok/s", text);
    }

    [Fact]
    public void Reports_unavailable_tools_and_vision_without_loadable_line()
    {
        var text = RuntimeFactsPrompt.Build(new RuntimeFactsPromptInput(
            ModelLabel: "text-only",
            ModelId: "ollama/text-only",
            ProviderName: "Ollama",
            ContextWindow: 8192,
            ExposureTier: ToolExposureTier.Tight,
            RouteSummary: "PureChat (model tools unavailable)",
            SupportsToolCalling: false,
            SupportsVision: false));

        Assert.Contains("Tool calling: unavailable for this model.", text);
        Assert.Contains("Tools attached (0): none.", text);
        Assert.DoesNotContain("loadable on demand", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Vision: not available.", text);
    }

    [Fact]
    public void Omni_mode_does_not_list_client_tools()
    {
        var text = RuntimeFactsPrompt.Build(new RuntimeFactsPromptInput(
            ModelLabel: "Omni",
            ModelId: "lemonade/omni",
            ProviderName: "Lemonade",
            ContextWindow: 131072,
            ExposureTier: ToolExposureTier.Roomy,
            SupportsToolCalling: false,
            IsOmniCollection: true,
            AttachedTools: ["should_not_appear"]));

        Assert.Contains("Lemonade Omni collection uses server-side tools; client tools are disabled.", text);
        Assert.DoesNotContain("should_not_appear", text);
    }

    [Fact]
    public void Long_tool_lists_are_bounded()
    {
        var names = Enumerable.Range(1, 60).Select(i => $"tool_{i:D2}").ToList();
        var text = RuntimeFactsPrompt.Build(new RuntimeFactsPromptInput(
            ModelLabel: "many-tools",
            ModelId: "many-tools",
            ProviderName: "Lemonade",
            ContextWindow: 131072,
            AttachedTools: names));

        Assert.Contains("(+36 more)", text);
        Assert.DoesNotContain("tool_25", text);
        Assert.True(text.Length <= RuntimeFactsPrompt.MaxChars);
    }

    [Fact]
    public void Oversized_runtime_block_is_capped()
    {
        var text = RuntimeFactsPrompt.Build(new RuntimeFactsPromptInput(
            ModelLabel: new string('x', 3000),
            ModelId: "model",
            ProviderName: "Lemonade",
            ContextWindow: 131072));

        Assert.Equal(RuntimeFactsPrompt.MaxChars, text.Length);
        Assert.EndsWith("(Runtime facts shortened to fit.)", text);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("Wiz-Ionic", true)]
    [InlineData("wiz-ionic", true)]
    [InlineData("Home", true)]
    [InlineData("Jarvis", false)]
    public void Assistant_default_recognizes_current_and_legacy_defaults(string? name, bool expected) =>
        Assert.Equal(expected, KeyStoreDefaults.IsDefaultAssistantName(name));

    [Fact]
    public void Default_assistant_name_is_wiz_ionic()
    {
        Assert.Equal("Wiz-Ionic", KeyStoreDefaults.DefaultAssistantName);
        Assert.Equal("Wiz-Ionic", KeyStoreDefaults.NormalizeAssistantName(" "));
    }
}
