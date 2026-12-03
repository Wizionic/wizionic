using Microsoft.JSInterop;

namespace App.Shared.Services;

internal static class ThemeInterop
{
    private const string JsPrefix = "appTheme.";

    public static ValueTask<string> GetSavedThemeAsync(IJSRuntime js, CancellationToken ct = default) =>
        js.InvokeAsync<string>($"{JsPrefix}getTheme", ct);

    public static ValueTask SaveThemeAsync(IJSRuntime js, string theme, CancellationToken ct = default) =>
        js.InvokeVoidAsync($"{JsPrefix}saveTheme", ct, theme);

    public static ValueTask ApplyAsync(IJSRuntime js, string theme, CancellationToken ct = default) =>
        js.InvokeVoidAsync($"{JsPrefix}apply", ct, theme);

    public static ValueTask InitSystemListenerAsync<T>(IJSRuntime js, DotNetObjectReference<T> dotnetRef, CancellationToken ct = default)
        where T : class =>
        js.InvokeVoidAsync($"{JsPrefix}initSystemListener", ct, dotnetRef);

    public static ValueTask DisposeSystemListenerAsync(IJSRuntime js, CancellationToken ct = default) =>
        js.InvokeVoidAsync($"{JsPrefix}disposeSystemListener", ct);

    public static ValueTask ApplySavedAsync(IJSRuntime js, CancellationToken ct = default) =>
        js.InvokeVoidAsync($"{JsPrefix}applyEarly", ct);

    public static ValueTask InitPersistentHooksAsync(IJSRuntime js, CancellationToken ct = default) =>
        js.InvokeVoidAsync($"{JsPrefix}initPersistentHooks", ct);

    public static ValueTask<MarkdownThemeState> GetMarkdownThemesAsync(IJSRuntime js, CancellationToken ct = default) =>
        js.InvokeAsync<MarkdownThemeState>($"{JsPrefix}getMarkdownThemes", ct);

    public static ValueTask SaveMarkdownThemeAsync(IJSRuntime js, string mode, string id, CancellationToken ct = default) =>
        js.InvokeVoidAsync($"{JsPrefix}saveMarkdownTheme", ct, mode, id);

    public static ValueTask ApplyMarkdownThemeAsync(IJSRuntime js, string id, CancellationToken ct = default) =>
        js.InvokeVoidAsync($"{JsPrefix}applyMarkdownTheme", ct, id);

    public static ValueTask<string> GetEffectiveThemeAsync(IJSRuntime js, string theme, CancellationToken ct = default) =>
        js.InvokeAsync<string>($"{JsPrefix}getEffectiveTheme", ct, theme);

}

public sealed record MarkdownThemeState(string? Light, string? Dark);