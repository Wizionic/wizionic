using System.Net;
using System.Text.RegularExpressions;

namespace App.Core.Storage;

/// <summary>Pure text-matching and snippet rules for local chat search.</summary>
public static class ChatSearchRules
{
    private static readonly Regex HtmlTag = new("<[^>]+>", RegexOptions.Compiled);

    public static string[] Tokenize(string? query) =>
        (query ?? "").ToLowerInvariant()
            .Split([' ', '\t', '\n', '\r', ',', '.', '?', '!', ';', ':', '/', '\\', '"', '\'', '(', ')', '[', ']'],
                StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.Length > 2)
            .Distinct()
            .ToArray();

    /// <summary>True for a visible chat message whose text should be searched.</summary>
    public static bool IsSearchableMessage(ChatMessage? message) =>
        message is { DeletedAt: null }
        && !string.IsNullOrWhiteSpace(message.Content)
        && (string.Equals(message.Role, "user", StringComparison.OrdinalIgnoreCase)
            || string.Equals(message.Role, "assistant", StringComparison.OrdinalIgnoreCase)
            || string.Equals(message.Role, "bot", StringComparison.OrdinalIgnoreCase));

    public static string ToPlain(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return "";
        var text = content
            .Replace("<br>", " ", StringComparison.OrdinalIgnoreCase)
            .Replace("<br/>", " ", StringComparison.OrdinalIgnoreCase)
            .Replace("<br />", " ", StringComparison.OrdinalIgnoreCase)
            .Replace("</p>", " ", StringComparison.OrdinalIgnoreCase)
            .Replace("</div>", " ", StringComparison.OrdinalIgnoreCase);
        text = HtmlTag.Replace(text, " ");
        text = WebUtility.HtmlDecode(text);
        return Regex.Replace(text, @"\s+", " ").Trim();
    }

    public static float Score(string? title, string? plainText, IReadOnlyList<string> tokens)
    {
        if (tokens.Count == 0)
            return 0;
        var titleHay = (title ?? "").ToLowerInvariant();
        var bodyHay = (plainText ?? "").ToLowerInvariant();
        var titleHits = tokens.Count(t => titleHay.Contains(t, StringComparison.Ordinal));
        var bodyHits = tokens.Count(t => bodyHay.Contains(t, StringComparison.Ordinal));
        if (titleHits == 0 && bodyHits == 0)
            return 0;
        var score = titleHits * 2f + bodyHits;
        // Matching every token is a much stronger result than one incidental token.
        if (titleHits + bodyHits == tokens.Count)
            score += tokens.Count * 0.5f;
        return score;
    }

    public static string Snippet(string? plain, string? query, int max = 160)
    {
        if (string.IsNullOrEmpty(plain))
            return "";
        max = Math.Clamp(max, 40, 400);
        var hay = plain.ToLowerInvariant();
        var needle = (query ?? "").Trim().ToLowerInvariant();
        var idx = needle.Length > 0 ? hay.IndexOf(needle, StringComparison.Ordinal) : -1;
        if (idx < 0)
        {
            foreach (var token in Tokenize(query))
            {
                idx = hay.IndexOf(token, StringComparison.Ordinal);
                if (idx >= 0)
                    break;
            }
        }
        if (idx < 0)
            idx = 0;
        var start = Math.Max(0, idx - 28);
        if (start > 0 && start + max < plain.Length)
        {
            // Keep a little context before the hit when the hit is near the end.
            start = Math.Max(0, Math.Min(start, plain.Length - max));
        }
        var length = Math.Min(max, plain.Length - start);
        var slice = plain.Substring(start, length);
        if (start > 0)
            slice = "…" + slice;
        if (start + length < plain.Length)
            slice += "…";
        return slice;
    }
}
