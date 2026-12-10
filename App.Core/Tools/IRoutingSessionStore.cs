namespace App.Core.Tools;

public sealed class RoutingSession
{
    public string? LastActiveModule { get; set; }
    public string? LastEntityActedOn { get; set; }
    public string? LastAction { get; set; }
    public DateTime? LastToolCallAt { get; set; }

    /// <summary>Last light.* entity successfully controlled in this conversation.</summary>
    public string? LastLightEntity { get; set; }

    /// <summary>Last media_player.* entity successfully controlled in this conversation.</summary>
    public string? LastMediaPlayerEntity { get; set; }

    public string? LastClimateEntity { get; set; }
    public string? LastCoverEntity { get; set; }

    /// <summary>Modules attached by the most recent routed turn (a hint, never enforced).</summary>
    public IReadOnlyList<string> LastModules { get; set; } = Array.Empty<string>();
    public DateTime? LastModulesAt { get; set; }

    public bool HasRecentModules(TimeSpan ttl) =>
        LastModules.Count > 0 &&
        LastModulesAt is { } at &&
        DateTime.UtcNow - at <= ttl;

    public bool IsActive(string module, TimeSpan ttl)
    {
        if (LastActiveModule != module || !LastToolCallAt.HasValue)
            return false;

        return DateTime.UtcNow - LastToolCallAt.Value <= ttl;
    }
}

/// <summary>
/// Per-conversation routing session for follow-up tool routing without keyword lists.
/// </summary>
public interface IRoutingSessionStore
{
    RoutingSession Get(string? conversationId);
    void RecordToolInvocation(string? conversationId, string module, string? entityId, string? action);

    /// <summary>Remembers attached modules for the router prompt hint (merged, capped, never enforced).</summary>
    void RecordModules(string? conversationId, IEnumerable<string> modules);
    void Clear(string? conversationId);
}
