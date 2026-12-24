using App.Core.Memory;

namespace App.Shared.Services.Memory;

/// <summary>No-op consolidation for host/SSR and tests.</summary>
public sealed class NullMemoryConsolidationService : IMemoryConsolidationService
{
    public static readonly NullMemoryConsolidationService Instance = new();
    private NullMemoryConsolidationService() { }

    public Task<MemoryConsolidationOutcome> ConsolidateAsync(string modelId, CancellationToken ct = default) =>
        Task.FromResult(MemoryConsolidationOutcome.Skipped);

    public Task<MemoryConsolidationOutcome> MaybeAutoConsolidateAsync(string? modelId, CancellationToken ct = default) =>
        Task.FromResult(MemoryConsolidationOutcome.Skipped);

    public Task<int> UndoLastConsolidationAsync(CancellationToken ct = default) =>
        Task.FromResult(0);
}
