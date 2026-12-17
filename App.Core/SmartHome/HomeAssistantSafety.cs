using System.Text.RegularExpressions;

namespace App.Core.SmartHome;

/// <summary>High-risk Home Assistant actions that need the user's own request.</summary>
public enum HaRiskKind
{
    None = 0,
    Lock,
    Alarm,
    GarageCover,
    ExtremeClimate
}

/// <summary>
/// Code-level safety for Home Assistant calls. A high-risk action is allowed only when the
/// user's own message asked for it (or is a short "yes" after the model offered), so the
/// model cannot lock a door, open a garage, arm an alarm, or set an extreme temperature on
/// its own initiative. Kept deliberately narrow so ordinary commands never trip it.
/// </summary>
public static class HomeAssistantSafety
{
    private static readonly Regex AffirmativeReply = new(
        @"\b(yes|yeah|yep|sure|ok|okay|confirm(ed)?|go ahead|do it|please do|proceed)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex LockWords = new(
        @"\b(lock|unlock|deadbolt|secure)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex AlarmWords = new(
        @"\b(alarm|disarm|arm|arming|security system|pin|code)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex GarageWords = new(
        @"\bgarage\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex ClimateWords = new(
        @"\b(thermostat|climate|heat|heating|cool|cooling|air conditioning|a/c|temperature|degrees?)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Which high-risk gate (if any) a call belongs to. Climate is handled separately
    /// because only extreme setpoints are gated.
    /// </summary>
    public static HaRiskKind RiskFor(string? domain, string? service, bool coverIsGarage = false)
    {
        var d = (domain ?? "").Trim().ToLowerInvariant();
        var s = (service ?? "").Trim().ToLowerInvariant();

        if (d == "lock" && s is "lock" or "unlock" or "open")
            return HaRiskKind.Lock;

        if (d == "alarm_control_panel" && (s.StartsWith("alarm_", StringComparison.Ordinal) || s == "trigger"))
            return HaRiskKind.Alarm;

        if (d == "cover" && coverIsGarage &&
            s is "open_cover" or "close_cover" or "toggle" or "set_cover_position" or "stop_cover")
            return HaRiskKind.GarageCover;

        return HaRiskKind.None;
    }

    /// <summary>
    /// Only clearly extreme temperature setpoints are gated; an unknown unit is never gated.
    /// °C: outside 5–35. °F: outside 41–95. Ordinary requests ("70", "22") stay well inside.
    /// </summary>
    public static bool IsExtremeClimate(double value, string? unitSystem)
    {
        var u = (unitSystem ?? "").Trim();
        if (u.Contains('F', StringComparison.OrdinalIgnoreCase))
            return value < 41 || value > 95;
        if (u.Contains('C', StringComparison.OrdinalIgnoreCase))
            return value < 5 || value > 35;
        return false;
    }

    /// <summary>
    /// True when the user's current message asked for this kind of action, or is a short
    /// affirmative answering the model's offer. For an extreme climate setpoint the user's
    /// message must also mention a temperature word or the requested number itself.
    /// </summary>
    public static bool UserAuthorized(HaRiskKind kind, string? message, double? requestedValue = null)
    {
        if (kind == HaRiskKind.None)
            return true;
        if (string.IsNullOrWhiteSpace(message))
            return false;

        var m = message.Trim().ToLowerInvariant();

        if (m.Length <= 30 && AffirmativeReply.IsMatch(m))
            return true;

        switch (kind)
        {
            case HaRiskKind.Lock:
                return LockWords.IsMatch(m);

            case HaRiskKind.Alarm:
                return AlarmWords.IsMatch(m);

            case HaRiskKind.GarageCover:
                return GarageWords.IsMatch(m);

            case HaRiskKind.ExtremeClimate:
                if (ClimateWords.IsMatch(m))
                    return true;
                if (requestedValue is double v)
                {
                    var text = v % 1 == 0
                        ? ((int)Math.Abs(v)).ToString()
                        : Math.Abs(v).ToString("0.#");
                    return Regex.IsMatch(m, $@"\b{Regex.Escape(text)}\b");
                }
                return false;

            default:
                return true;
        }
    }

    /// <summary>The message returned to the model when a high-risk call is refused.</summary>
    public static string GateMessage(HaRiskKind kind, string target)
    {
        var what = kind switch
        {
            HaRiskKind.Lock => $"Locking or unlocking {target}",
            HaRiskKind.Alarm => $"Arming or disarming {target}",
            HaRiskKind.GarageCover => $"Opening or closing {target}",
            HaRiskKind.ExtremeClimate => $"Setting {target} to an extreme temperature",
            _ => $"That action on {target}"
        };
        return what + " needs the user's explicit request. Ask them to confirm in their next message; " +
               "do not call it again until they do.";
    }
}
