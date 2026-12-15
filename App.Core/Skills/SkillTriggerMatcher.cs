namespace App.Core.Skills;

/// <summary>Metadata the matcher needs for one enabled skill.</summary>
public sealed record SkillTriggerInput(string Id, string Name, IReadOnlyList<string> TriggerPhrases);

/// <summary>A unique skill matched by one of its trigger phrases, and the phrase that matched.</summary>
public sealed record SkillTriggerMatch(string Id, string Name, string Phrase);

/// <summary>
/// Matches a chat message against enabled skills' trigger phrases (and their hyphenated
/// name as a phrase). Deliberately conservative: a phrase must be at least two words, whole
/// words only, and exactly one skill may match. A message that talks about a skill
/// ("how do I use the party lights skill") is not a trigger.
/// </summary>
public static class SkillTriggerMatcher
{
    public static SkillTriggerMatch? Match(string? message, IEnumerable<SkillTriggerInput> skills)
    {
        if (string.IsNullOrWhiteSpace(message))
            return null;

        var m = Normalize(message);
        if (m.Length == 0 || ContainsWord(m, "skill") || ContainsWord(m, "skills"))
            return null;

        SkillTriggerMatch? found = null;
        foreach (var skill in skills)
        {
            var candidates = new List<string>();
            foreach (var phrase in skill.TriggerPhrases)
            {
                var normalized = Normalize(phrase);
                if (IsUsable(normalized) && !candidates.Contains(normalized))
                    candidates.Add(normalized);
            }

            var namePhrase = Normalize((skill.Name ?? "").Replace('-', ' ').Replace('_', ' '));
            if (IsUsable(namePhrase) && !candidates.Contains(namePhrase))
                candidates.Add(namePhrase);

            // Check the longest phrase first so "turn this image 3d" wins over "image 3d".
            candidates.Sort((a, b) => b.Length.CompareTo(a.Length));

            foreach (var candidate in candidates)
            {
                if (!ContainsPhrase(m, candidate))
                    continue;

                if (found is not null && !string.Equals(found.Id, skill.Id, StringComparison.OrdinalIgnoreCase))
                    return null; // ambiguous: two skills claim this message

                if (found is null || candidate.Length > found.Phrase.Length)
                    found = new SkillTriggerMatch(skill.Id, skill.Name, candidate);
                break; // a skill's longest phrase is enough; move to the next skill
            }
        }

        return found;
    }

    /// <summary>Lowercase, punctuation collapsed to single spaces, trimmed.</summary>
    internal static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";

        var chars = new char[text.Length + 1];
        var n = 0;
        var pendingSpace = false;
        foreach (var raw in text.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(raw) || raw == '%')
            {
                if (pendingSpace && n > 0)
                    chars[n++] = ' ';
                pendingSpace = false;
                chars[n++] = raw;
            }
            else
            {
                pendingSpace = true;
            }
        }

        return new string(chars, 0, n);
    }

    private static bool IsUsable(string phrase)
    {
        if (phrase.Length < 6)
            return false;

        var words = phrase.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length >= 2;
    }

    private static bool ContainsPhrase(string normalizedMessage, string normalizedPhrase) =>
        $" {normalizedMessage} ".Contains($" {normalizedPhrase} ", StringComparison.Ordinal);

    private static bool ContainsWord(string text, string word) =>
        $" {text} ".Contains($" {word} ", StringComparison.Ordinal);
}
