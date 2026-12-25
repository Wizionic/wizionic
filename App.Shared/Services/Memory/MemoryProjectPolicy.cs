using App.Core.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace App.Shared.Services.Memory;

/// <summary>Reads the per-project "use account memories" switch. Missing/legacy projects default to on.</summary>
internal static class MemoryProjectPolicy
{
    public static async Task<bool> UseAccountMemoryAsync(IServiceScopeFactory scopeFactory, string? projectScope)
    {
        if (string.IsNullOrWhiteSpace(projectScope)) return true;
        try
        {
            using var scope = scopeFactory.CreateScope();
            var projects = scope.ServiceProvider.GetService<ProjectStore>();
            if (projects is null) return true;
            var info = await projects.ReadAsync<ProjectInfo>(projectScope);
            return info?.UseAccountMemory ?? true;
        }
        catch
        {
            return true;
        }
    }
}
