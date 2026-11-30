using System.Text;
using System.Text.RegularExpressions;

namespace App.Core.Skills;

/// <summary>
/// Small, formatting-preserving edits to SKILL.md. Only the target section changes,
/// so version diffs stay readable.
/// </summary>
public static class SkillMarkdownEditor
{
    public const string DeviceFactsHeading = "Device facts (verified)";

    private static readonly Regex DeviceFactsHeadingRegex =
        new(@"(?im)^##\s+device\s+facts(?:\s*\(verified\))?\s*$");

    private static readonly Regex StepsHeadingRegex =
        new(@"(?im)^##\s+steps\s*$");

    private static readonly Regex AnyH2Regex =
        new(@"(?m)^##\s+");

    private static readonly Regex TopLevelVersionRegex =
        new(@"(?m)^version\s*:\s*.*$");

    private static readonly Regex MetadataHeadingRegex =
        new(@"(?m)^metadata\s*:\s*$");

    private static readonly Regex IndentedVersionRegex =
        new(@"(?m)^([ \t]+)version\s*:\s*.*$");

    /// <summary>Append a bullet to the verified-facts section, creating it before Steps if needed.</summary>
    public static string AppendFact(string markdown, string fact)
    {
        var text = Normalize(markdown);
        var value = CleanFact(fact);
        if (value.Length == 0)
            return text;

        if (ContainsFact(text, value))
            return text;

        var bullet = "- " + value;

        var facts = DeviceFactsHeadingRegex.Match(text);
        if (facts.Success)
        {
            var sectionEnd = FindNextHeading(text, facts.Index + facts.Length);
            var existing = text[(facts.Index + facts.Length)..sectionEnd].Trim();
            var body = existing.Length == 0 ? bullet : existing + "\n" + bullet;
            var replacement = text[facts.Index..(facts.Index + facts.Length)] + "\n\n" + body + "\n\n";
            return (text[..facts.Index] + replacement + text[sectionEnd..].TrimStart('\n')).TrimEnd() + "\n";
        }

        var steps = StepsHeadingRegex.Match(text);
        if (steps.Success)
        {
            var section = $"## {DeviceFactsHeading}\n\n{bullet}\n\n";
            return text[..steps.Index] + section + text[steps.Index..];
        }

        return text.TrimEnd() + $"\n\n## {DeviceFactsHeading}\n\n{bullet}\n";
    }

    public static bool ContainsFact(string? markdown, string fact)
    {
        if (string.IsNullOrWhiteSpace(markdown) || string.IsNullOrWhiteSpace(fact))
            return false;

        var wanted = CleanFact(fact);
        foreach (var raw in Normalize(markdown).Split('\n'))
        {
            var line = CleanFact(raw);
            if (line.Length > 0 && line.Equals(wanted, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>Read <c>metadata.version</c> (or a top-level version field).</summary>
    public static string GetVersion(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
            return "1.0";

        try
        {
            var doc = SkillMarkdown.Parse(markdown);
            return string.IsNullOrWhiteSpace(doc.Version) ? "1.0" : doc.Version.Trim();
        }
        catch
        {
            return "1.0";
        }
    }

    /// <summary>Replace the version in frontmatter without re-serializing the rest of the file.</summary>
    public static string SetVersion(string markdown, string version)
    {
        var text = Normalize(markdown);
        var label = string.IsNullOrWhiteSpace(version) ? "1.0" : version.Trim();
        if (!text.StartsWith("---", StringComparison.Ordinal))
            return text;

        var end = text.IndexOf("\n---", 3, StringComparison.Ordinal);
        if (end < 0)
            return text;

        var yaml = text[3..end].Trim('\n');
        var body = text[(end + 4)..];

        var top = TopLevelVersionRegex.Match(yaml);
        if (top.Success)
        {
            yaml = yaml[..top.Index] + $"version: \"{Escape(label)}\"" + yaml[(top.Index + top.Length)..];
        }
        else
        {
            var meta = MetadataHeadingRegex.Match(yaml);
            if (meta.Success)
            {
                var indented = IndentedVersionRegex.Match(yaml);
                if (indented.Success)
                {
                    yaml = yaml[..indented.Index] + $"{indented.Groups[1].Value}version: \"{Escape(label)}\"" +
                           yaml[(indented.Index + indented.Length)..];
                }
                else
                {
                    var insertAt = meta.Index + meta.Length;
                    yaml = yaml[..insertAt] + $"\n  version: \"{Escape(label)}\"" + yaml[insertAt..];
                }
            }
            else
            {
                yaml = yaml.TrimEnd() + $"\nmetadata:\n  version: \"{Escape(label)}\"";
            }
        }

        return $"---\n{yaml.Trim('\n')}\n---{body}";
    }

    /// <summary>Bump a semver-ish label. Facts bump the patch; content edits bump the minor.</summary>
    public static string BumpVersion(string? current, string changeType)
    {
        var label = string.IsNullOrWhiteSpace(current) ? "1.0" : current.Trim();
        var parts = label.Split('.', StringSplitOptions.TrimEntries);
        var numbers = new List<int>();
        foreach (var part in parts)
        {
            if (!int.TryParse(part, out var n) || n < 0)
                return changeType == SkillChangeType.Fact ? "1.0.1" : "1.1";
            numbers.Add(n);
        }

        if (numbers.Count == 0)
            return changeType == SkillChangeType.Fact ? "1.0.1" : "1.1";

        if (string.Equals(changeType, SkillChangeType.Fact, StringComparison.OrdinalIgnoreCase))
        {
            if (numbers.Count == 1)
                numbers.Add(0);
            numbers[^1]++;
            return string.Join('.', numbers);
        }

        if (numbers.Count == 1)
            numbers.Add(0);
        numbers[1]++;
        for (var i = 2; i < numbers.Count; i++)
            numbers[i] = 0;
        return string.Join('.', numbers);
    }

    /// <summary>Unified diff with 3 lines of context. Empty when the texts are identical.</summary>
    public static string Diff(string? oldText, string? newText, int context = 3)
    {
        var a = Normalize(oldText ?? "").Split('\n');
        var b = Normalize(newText ?? "").Split('\n');

        if (a.Length == 1 && a[0].Length == 0) a = [];
        if (b.Length == 1 && b[0].Length == 0) b = [];

        if (a.Length == b.Length && a.SequenceEqual(b, StringComparer.Ordinal))
            return "";

        var n = a.Length;
        var m = b.Length;
        var dp = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
        {
            for (var j = m - 1; j >= 0; j--)
            {
                dp[i, j] = a[i] == b[j]
                    ? dp[i + 1, j + 1] + 1
                    : Math.Max(dp[i + 1, j], dp[i, j + 1]);
            }
        }

        var ops = new List<(char Op, string Line)>(n + m);
        int x = 0, y = 0;
        while (x < n && y < m)
        {
            if (a[x] == b[y])
            {
                ops.Add((' ', a[x]));
                x++;
                y++;
            }
            else if (dp[x + 1, y] >= dp[x, y + 1])
            {
                ops.Add(('-', a[x]));
                x++;
            }
            else
            {
                ops.Add(('+', b[y]));
                y++;
            }
        }
        while (x < n) ops.Add(('-', a[x++]));
        while (y < m) ops.Add(('+', b[y++]));

        var changed = new List<int>();
        for (var i = 0; i < ops.Count; i++)
        {
            if (ops[i].Op != ' ')
                changed.Add(i);
        }
        if (changed.Count == 0)
            return "";

        // Merge nearby changes into hunks.
        var hunks = new List<(int Start, int End)>();
        foreach (var idx in changed)
        {
            var start = Math.Max(0, idx - context);
            var end = Math.Min(ops.Count, idx + context + 1);
            if (hunks.Count > 0 && start <= hunks[^1].End)
                hunks[^1] = (hunks[^1].Start, Math.Max(hunks[^1].End, end));
            else
                hunks.Add((start, end));
        }

        var sb = new StringBuilder();
        sb.AppendLine("--- live");
        sb.AppendLine("+++ proposed");

        var oldLine = 1;
        var newLine = 1;
        var cursor = 0;
        foreach (var (start, end) in hunks)
        {
            while (cursor < start)
            {
                if (ops[cursor].Op != '+') oldLine++;
                if (ops[cursor].Op != '-') newLine++;
                cursor++;
            }

            var oldCount = 0;
            var newCount = 0;
            for (var i = start; i < end; i++)
            {
                if (ops[i].Op != '+') oldCount++;
                if (ops[i].Op != '-') newCount++;
            }

            sb.Append("@@ -").Append(oldLine).Append(',').Append(oldCount)
              .Append(" +").Append(newLine).Append(',').Append(newCount).AppendLine(" @@");

            for (var i = start; i < end; i++)
            {
                var (op, line) = ops[i];
                sb.Append(op).AppendLine(line);
                if (op != '+') oldLine++;
                if (op != '-') newLine++;
            }
            cursor = end;
        }

        return sb.ToString().TrimEnd();
    }

    private static int FindNextHeading(string text, int from)
    {
        var match = AnyH2Regex.Match(text, Math.Min(from, text.Length));
        return match.Success ? match.Index : text.Length;
    }

    private static string CleanFact(string value)
    {
        var s = Regex.Replace((value ?? "").Trim(), @"\s+", " ");
        while (s.Length > 0 && (s[0] is '-' or '*' or '•'))
            s = s[1..].TrimStart();
        return s.Trim();
    }

    private static string Normalize(string value) =>
        (value ?? "").Replace("\r\n", "\n").Replace('\r', '\n');

    private static string Escape(string value) =>
        value.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
