using Microsoft.JSInterop;

namespace App.Shared.Services;

public sealed class ThemeService
{
    public const string DefaultThemeId = "app-light";
    public const string DefaultMarkdownLightThemeId = "light-ocean";
    public const string DefaultMarkdownDarkThemeId = "dark-opencode";

    private static readonly ThemeOption[] ThemeCatalog =
    [
        new("system",           "System default"),
        new("app-light",        "Light"),
        new("light-blue",       "Bluish Light"),
        new("app-dark",         "Dark"),
        new("slate",            "Slate"),
        new("dark-blue",        "Dark Blue"),
        new("bella-purple",     "Bella Purple"),
        new("catppuccin-latte", "Catppuccin Latte"),
        new("dracula",          "Dracula"),
        new("github-light",     "Github Light"),
        new("nord",             "Nord"),
        new("solarized-light",  "Solarized Light"),
    ];

    public static readonly IReadOnlyList<MarkdownThemeOption> LightMarkdownThemes =
    [
        new("light-ocean",     "Ocean"),
        new("light-parchment", "Parchment"),
        new("light-candy",     "Candy"),
    ];

    public static readonly IReadOnlyList<MarkdownThemeOption> DarkMarkdownThemes =
    [
        new("dark-opencode",  "OpenCode"),
        new("dark-synthwave", "Synthwave"),
        new("dark-gruvbox",   "Gruvbox"),
    ];

    private string _theme = DefaultThemeId;
    private string _markdownLight = DefaultMarkdownLightThemeId;
    private string _markdownDark = DefaultMarkdownDarkThemeId;
    private bool _isDark;
    private bool _initialized;

    public event Action? OnChanged;

    public string Theme => _theme;
    public bool IsInitialized => _initialized;
    public bool IsDark => _isDark;
    public string MarkdownLightTheme => _markdownLight;
    public string MarkdownDarkTheme => _markdownDark;
    public string MarkdownTheme => _isDark ? _markdownDark : _markdownLight;
    public IReadOnlyList<MarkdownThemeOption> AvailableMarkdownThemes =>
        _isDark ? DarkMarkdownThemes : LightMarkdownThemes;

    public IReadOnlyList<ThemeOption> AvailableThemes => ThemeCatalog;

    public async Task InitializeAsync<T>(IJSRuntime js, DotNetObjectReference<T>? systemListener, CancellationToken ct = default)
        where T : class
    {
        if (_initialized)
        {
            await ApplyAsync(js, ct);
            return;
        }

        var saved = await ThemeInterop.GetSavedThemeAsync(js, ct);
        _theme = NormalizeTheme(saved);
        await LoadMarkdownThemesAsync(js, ct);
        await RefreshIsDarkAsync(js, ct);
        _initialized = true;

        await ApplyAsync(js, ct);

        if (systemListener != null)
            await ThemeInterop.InitSystemListenerAsync(js, systemListener, ct);

        OnChanged?.Invoke();
    }

    public async Task SetThemeAsync(string theme, IJSRuntime js, CancellationToken ct = default)
    {
        var normalized = NormalizeTheme(theme);
        var changed = _theme != normalized;
        _theme = normalized;
        if (changed)
            await ThemeInterop.SaveThemeAsync(js, _theme, ct);
        await ApplyAsync(js, ct);
        await RefreshIsDarkAsync(js, ct);
        if (changed) OnChanged?.Invoke();
    }

    public async Task SetMarkdownThemeAsync(string id, IJSRuntime js, CancellationToken ct = default)
    {
        var options = _isDark ? DarkMarkdownThemes : LightMarkdownThemes;
        var fallback = _isDark ? DefaultMarkdownDarkThemeId : DefaultMarkdownLightThemeId;
        var normalized = NormalizeMarkdownTheme(id, options, fallback);
        var changed = _isDark ? _markdownDark != normalized : _markdownLight != normalized;

        if (_isDark)
        {
            _markdownDark = normalized;
            await ThemeInterop.SaveMarkdownThemeAsync(js, "dark", normalized, ct);
        }
        else
        {
            _markdownLight = normalized;
            await ThemeInterop.SaveMarkdownThemeAsync(js, "light", normalized, ct);
        }

        await ThemeInterop.ApplyMarkdownThemeAsync(js, normalized, ct);
        if (changed) OnChanged?.Invoke();
    }

    /// <summary>Used by appearance sync import. Null values keep the existing choice.</summary>
    public async Task SetMarkdownThemesAsync(string? light, string? dark, IJSRuntime js, CancellationToken ct = default)
    {
        var nextLight = string.IsNullOrWhiteSpace(light)
            ? _markdownLight
            : NormalizeMarkdownTheme(light, LightMarkdownThemes, DefaultMarkdownLightThemeId);
        var nextDark = string.IsNullOrWhiteSpace(dark)
            ? _markdownDark
            : NormalizeMarkdownTheme(dark, DarkMarkdownThemes, DefaultMarkdownDarkThemeId);

        var changed = nextLight != _markdownLight || nextDark != _markdownDark;
        _markdownLight = nextLight;
        _markdownDark = nextDark;

        try
        {
            await ThemeInterop.SaveMarkdownThemeAsync(js, "light", _markdownLight, ct);
            await ThemeInterop.SaveMarkdownThemeAsync(js, "dark", _markdownDark, ct);
            await ThemeInterop.ApplyMarkdownThemeAsync(js, MarkdownTheme, ct);
        }
        catch
        {
            // JS may be unavailable during early render; the values are still held.
        }

        if (changed) OnChanged?.Invoke();
    }

    public async Task ApplyAsync(IJSRuntime js, CancellationToken ct = default) =>
        await ThemeInterop.ApplyAsync(js, _theme, ct);

    public async Task HandleSystemColorSchemeChangedAsync(IJSRuntime js, CancellationToken ct = default)
    {
        if (_theme != "system") return;
        await ApplyAsync(js, ct);
        await RefreshIsDarkAsync(js, ct);
        OnChanged?.Invoke();
    }

    public async Task SyncFromStorageAndApplyAsync(IJSRuntime js, CancellationToken ct = default)
    {
        var saved = await ThemeInterop.GetSavedThemeAsync(js, ct);
        var normalized = NormalizeTheme(saved);
        var changed = _theme != normalized;
        var oldLight = _markdownLight;
        var oldDark = _markdownDark;
        _theme = normalized;
        await LoadMarkdownThemesAsync(js, ct);
        await RefreshIsDarkAsync(js, ct);
        changed |= oldLight != _markdownLight || oldDark != _markdownDark;
        _initialized = true;
        await ApplyAsync(js, ct);
        if (changed) OnChanged?.Invoke();
    }

    public static bool IsDarkThemeId(string? themeId) =>
        themeId is "app-dark" or "slate" or "dark-blue" or "dracula" or "nord";

    private async Task LoadMarkdownThemesAsync(IJSRuntime js, CancellationToken ct)
    {
        try
        {
            var state = await ThemeInterop.GetMarkdownThemesAsync(js, ct);
            _markdownLight = NormalizeMarkdownTheme(state?.Light, LightMarkdownThemes, DefaultMarkdownLightThemeId);
            _markdownDark = NormalizeMarkdownTheme(state?.Dark, DarkMarkdownThemes, DefaultMarkdownDarkThemeId);
        }
        catch
        {
            // Keep defaults / current values when JS is unavailable.
        }
    }

    private async Task RefreshIsDarkAsync(IJSRuntime js, CancellationToken ct)
    {
        try
        {
            var effective = await ThemeInterop.GetEffectiveThemeAsync(js, _theme, ct);
            _isDark = IsDarkThemeId(effective);
        }
        catch
        {
            _isDark = IsDarkThemeId(_theme);
        }
    }

    private static string NormalizeTheme(string? theme) =>
        ThemeCatalog.Any(t => t.Id == theme) ? theme! : DefaultThemeId;

    private static string NormalizeMarkdownTheme(
        string? id,
        IReadOnlyList<MarkdownThemeOption> options,
        string fallback)
    {
        id = id switch
        {
            "light-mint" => "light-ocean",
            "light-ember" => "light-parchment",
            "dark-tokyo" => "dark-synthwave",
            "dark-dracula" => "dark-synthwave",
            _ => id
        };
        return options.Any(o => o.Id == id) ? id! : fallback;
    }
}

public readonly record struct ThemeOption(string Id, string DisplayName);
public readonly record struct MarkdownThemeOption(string Id, string DisplayName);
