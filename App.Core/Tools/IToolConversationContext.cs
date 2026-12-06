namespace App.Core.Tools;

/// <summary>
/// Ambient conversation id for tool modules during a completion
/// (same pattern as tool execution trace — no AsyncLocal for WASM).
/// </summary>
public interface IToolConversationContext
{
    string? ConversationId { get; set; }

    /// <summary>Catalog model id for the current completion (provenance for drafts/facts).</summary>
    string? ModelId { get; set; }

    /// <summary>The current user message, for tools that need intent context (e.g. animate an image).</summary>
    string? LastUserMessage { get; set; }

    /// <summary>chat | manual | workflow | a2a.</summary>
    string? Source { get; set; }

    /// <summary>Skill run log id when the completion is a skill run.</summary>
    string? RunLogId { get; set; }
}
