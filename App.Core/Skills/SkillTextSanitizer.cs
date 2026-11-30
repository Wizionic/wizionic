using System.Text.RegularExpressions;

namespace App.Core.Skills;

/// <summary>Redacts credentials that must never be copied into a skill or its audit evidence.</summary>
public static class SkillTextSanitizer
{
    private static readonly Regex[] SecretPatterns =
    [
        new(@"\bsk-[A-Za-z0-9_\-]{16,}\b"),
        new(@"\bghp_[A-Za-z0-9]{16,}\b"),
        new(@"\bgithub_pat_[A-Za-z0-9_]{20,}\b"),
        new(@"(?i)\bBearer\s+[A-Za-z0-9._\-]+"),
        new(@"(?i)\b(api[_-]?key|token|password|secret)\s*[:=]\s*[^\s,;]+")
    ];

    public static string Redact(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return "";

        var text = value;
        foreach (var pattern in SecretPatterns)
            text = pattern.Replace(text, "[redacted]");
        return text;
    }
}
