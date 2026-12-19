using App.Core.UI;
using Microsoft.JSInterop;

namespace App.Maui.Services;

public class MauiSidebarState : ISidebarState
{
    private bool _isCollapsed;

    public bool IsCollapsed
    {
        get => _isCollapsed;
        set
        {
            if (_isCollapsed != value)
            {
                _isCollapsed = value;
                OnChanged?.Invoke();
            }
        }
    }

    public event Action? OnChanged;

    public void Toggle() => IsCollapsed = !IsCollapsed;

    public void SetCollapsedSilently(bool collapsed) => _isCollapsed = collapsed;

    public async Task SetCollapsedAsync(bool collapsed, IJSRuntime? js = null, CancellationToken ct = default)
    {
        if (IsCollapsed != collapsed)
            IsCollapsed = collapsed;

        if (js is null)
            return;

        try
        {
            // Persist and apply through the shared sidebar module (not the old DOM-only alias).
            await js.InvokeVoidAsync("appSidebar.setCollapsed", ct, collapsed,
                new { source = "MauiSidebarState.SetCollapsedAsync" });
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[MauiSidebarState] SetCollapsedAsync failed: {ex.Message}");
        }
    }

    public Task CollapseIfMobileAsync(IJSRuntime? js = null, CancellationToken ct = default) => Task.CompletedTask;
}
