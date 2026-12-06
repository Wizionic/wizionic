using App.Core.Storage;

namespace App.Core.Lemonade;

/// <summary>
/// Best-effort classification of Lemonade audio-generation models so the UI can
/// offer separate Music and Sound-effect slots. The service still accepts any
/// audio-generation model when a user explicitly selects one.
/// </summary>
public static class LemonadeAudioModelKind
{
    public static bool IsMusic(LemonadeModelSettings model)
    {
        var key = Key(model);
        return key.Contains("ace", StringComparison.OrdinalIgnoreCase)
               || key.Contains("music", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsSfx(LemonadeModelSettings model)
    {
        var key = Key(model);
        return key.Contains("thinksound", StringComparison.OrdinalIgnoreCase)
               || key.Contains("sfx", StringComparison.OrdinalIgnoreCase)
               || key.Contains("sound", StringComparison.OrdinalIgnoreCase)
               || key.Contains("moss", StringComparison.OrdinalIgnoreCase);
    }

    private static string Key(LemonadeModelSettings model) =>
        $"{model.Name} {model.Recipe} {model.Label}";
}
