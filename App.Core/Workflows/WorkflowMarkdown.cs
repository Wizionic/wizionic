using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace App.Core.Workflows;

/// <summary>
/// Minimal YAML parse/serialize for wizionic.workflow/v1 (nested maps, scalars only).
/// </summary>
public static class WorkflowMarkdown
{
    public const string SchemaId = "wizionic.workflow/v1";
    public const string SchemaIdV2 = "wizionic.workflow/v2";

    private static readonly Regex IdPattern = new(
        @"^[a-z0-9](?:[a-z0-9]|-(?=[a-z0-9])){0,62}[a-z0-9]$|^[a-z0-9]$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static bool IsValidId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 64) return false;
        if (id.Contains("--") || id.StartsWith('-') || id.EndsWith('-')) return false;
        foreach (var c in id)
        {
            if (c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or (>= 'A' and <= 'Z'))
                continue;
            return false;
        }
        return true;
    }

    public static string NormalizeId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var s = raw.Trim().ToLowerInvariant();
        var sb = new StringBuilder(s.Length);
        char prev = '\0';
        foreach (var c in s)
        {
            char ch = c is >= 'a' and <= 'z' or >= '0' and <= '9' ? c
                : c is ' ' or '_' or '.' ? '-'
                : c == '-' ? '-'
                : '\0';
            if (ch == '\0') continue;
            if (ch == '-' && (sb.Length == 0 || prev == '-')) continue;
            sb.Append(ch);
            prev = ch;
        }
        while (sb.Length > 0 && sb[^1] == '-') sb.Length--;
        if (sb.Length > 64) sb.Length = 64;
        while (sb.Length > 0 && sb[^1] == '-') sb.Length--;
        return sb.ToString();
    }

    public static WorkflowDocument Parse(string yaml)
    {
        var doc = new WorkflowDocument();
        if (string.IsNullOrWhiteSpace(yaml)) return doc;

        var normalized = yaml.Replace("\r\n", "\n").Replace('\r', '\n');
        var (steps, remaining) = ExtractSteps(normalized);
        doc.Steps = steps;

        var lines = remaining.Split('\n');
        string section = "";
        foreach (var raw in lines)
        {
            var line = raw;
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#'))
                continue;

            var indent = 0;
            while (indent < line.Length && line[indent] == ' ') indent++;
            var trimmed = line.Trim();
            var colon = trimmed.IndexOf(':');
            if (colon <= 0) continue;
            var key = trimmed[..colon].Trim();
            var val = Unquote(trimmed[(colon + 1)..].Trim());

            if (indent == 0)
            {
                section = key.ToLowerInvariant();
                switch (section)
                {
                    case "schema":
                        doc.Schema = string.IsNullOrEmpty(val) ? SchemaId : val;
                        break;
                    case "id":
                        doc.Id = NormalizeId(val);
                        break;
                    case "name":
                        doc.Name = val;
                        break;
                    case "enabled":
                        doc.Enabled = ParseBool(val, true);
                        break;
                    case "trigger":
                    case "orchestrator":
                    case "execute_skill":
                    case "calendar":
                        break;
                }
                continue;
            }

            if (indent >= 2)
            {
                switch (section)
                {
                    case "trigger":
                        if (key.Equals("type", StringComparison.OrdinalIgnoreCase))
                            doc.Trigger.Type = string.IsNullOrEmpty(val) ? "manual" : val.ToLowerInvariant();
                        else if (key.Equals("expression", StringComparison.OrdinalIgnoreCase))
                            doc.Trigger.Expression = val;
                        else if (key.Equals("timezone", StringComparison.OrdinalIgnoreCase))
                            doc.Trigger.Timezone = string.IsNullOrEmpty(val) ? "local" : val;
                        break;
                    case "orchestrator":
                        if (key.Equals("strategy", StringComparison.OrdinalIgnoreCase))
                            doc.Orchestrator.Strategy = string.IsNullOrEmpty(val) ? "fallback_chain" : val.ToLowerInvariant();
                        else if (key.Equals("preferred_model", StringComparison.OrdinalIgnoreCase))
                            doc.Orchestrator.PreferredModel = val;
                        else if (key.Equals("fallback_model", StringComparison.OrdinalIgnoreCase))
                            doc.Orchestrator.FallbackModel = val;
                        break;
                    case "execute_skill":
                        if (key.Equals("id", StringComparison.OrdinalIgnoreCase))
                            doc.ExecuteSkill.Id = val;
                        else if (key.Equals("user_message", StringComparison.OrdinalIgnoreCase))
                            doc.ExecuteSkill.UserMessage = val;
                        break;
                    case "calendar":
                        if (key.Equals("project", StringComparison.OrdinalIgnoreCase))
                            doc.Calendar.Project = ParseBool(val, true);
                        else if (key.Equals("title", StringComparison.OrdinalIgnoreCase))
                            doc.Calendar.Title = val;
                        else if (key.Equals("color", StringComparison.OrdinalIgnoreCase))
                            doc.Calendar.Color = string.IsNullOrEmpty(val) ? "#7c3aed" : val;
                        break;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(doc.Name) && !string.IsNullOrWhiteSpace(doc.Id))
            doc.Name = doc.Id;
        if (doc.Steps.Count > 0)
            doc.Schema = SchemaIdV2;
        return doc;
    }

    /// <summary>
    /// Pull the v2 <c>steps:</c> list out before the scalar section parser runs.
    /// Supports <c>- skill: …</c> plus indented step fields.
    /// </summary>
    private static (List<WorkflowStep> Steps, string Remaining) ExtractSteps(string yaml)
    {
        var lines = yaml.Split('\n').ToList();
        var start = -1;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Trim() == "steps:" && line.Length == line.TrimStart().Length)
            {
                start = i;
                break;
            }
        }

        if (start < 0)
            return (new List<WorkflowStep>(), yaml);

        var end = lines.Count;
        for (var i = start + 1; i < lines.Count; i++)
        {
            var line = lines[i];
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#'))
                continue;
            var indent = line.Length - line.TrimStart().Length;
            if (indent == 0)
            {
                end = i;
                break;
            }
        }

        var steps = new List<WorkflowStep>();
        WorkflowStep? current = null;
        for (var i = start + 1; i < end; i++)
        {
            var raw = lines[i];
            if (string.IsNullOrWhiteSpace(raw) || raw.TrimStart().StartsWith('#'))
                continue;

            var trimmed = raw.Trim();
            if (trimmed.StartsWith('-'))
            {
                current = new WorkflowStep();
                steps.Add(current);
                var rest = trimmed[1..].Trim();
                if (rest.Length == 0)
                    continue;
                ApplyStepLine(current, rest);
                continue;
            }

            if (current is not null)
                ApplyStepLine(current, trimmed);
        }

        var remaining = string.Join('\n', lines.Take(start).Concat(lines.Skip(end)));
        return (steps, remaining);
    }

    private static void ApplyStepLine(WorkflowStep step, string line)
    {
        var colon = line.IndexOf(':');
        if (colon <= 0)
            return;

        var key = line[..colon].Trim().ToLowerInvariant().Replace("_", "");
        var val = Unquote(line[(colon + 1)..].Trim());
        switch (key)
        {
            case "skill":
            case "id":
            case "skillid":
                step.SkillId = val;
                break;
            case "usermessage":
            case "message":
                step.UserMessage = val;
                break;
            case "continueonerror":
                step.ContinueOnError = ParseBool(val, false);
                break;
            case "usepreviousresult":
                step.UsePreviousResult = ParseBool(val, false);
                break;
            case "label":
            case "name":
                step.Label = val;
                break;
            case "parametersjson":
                try
                {
                    step.Parameters = JsonSerializer.Deserialize<Dictionary<string, string>>(val)
                        ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                }
                catch
                {
                    // ignore malformed parameters
                }
                break;
        }
    }

    public static string Serialize(WorkflowDocument doc)
    {
        var s = new StringBuilder();
        var multi = doc.Steps.Count > 1 ||
                    (doc.Steps.Count > 0 &&
                     string.Equals(doc.Schema, SchemaIdV2, StringComparison.OrdinalIgnoreCase));
        var schema = multi
            ? SchemaIdV2
            : (string.IsNullOrWhiteSpace(doc.Schema) ? SchemaId : doc.Schema);

        s.Append("schema: ").AppendLine(YamlScalar(schema));
        s.Append("id: ").AppendLine(YamlScalar(doc.Id ?? ""));
        s.Append("name: ").AppendLine(YamlScalar(doc.Name ?? doc.Id ?? ""));
        s.Append("enabled: ").AppendLine(doc.Enabled ? "true" : "false");
        s.AppendLine("trigger:");
        s.Append("  type: ").AppendLine(YamlScalar(doc.Trigger.Type ?? "manual"));
        if (!string.IsNullOrWhiteSpace(doc.Trigger.Expression))
            s.Append("  expression: ").AppendLine(YamlScalar(doc.Trigger.Expression));
        s.Append("  timezone: ").AppendLine(YamlScalar(doc.Trigger.Timezone ?? "local"));
        s.AppendLine("orchestrator:");
        s.Append("  strategy: ").AppendLine(YamlScalar(doc.Orchestrator.Strategy ?? "fallback_chain"));
        if (!string.IsNullOrWhiteSpace(doc.Orchestrator.PreferredModel))
            s.Append("  preferred_model: ").AppendLine(YamlScalar(doc.Orchestrator.PreferredModel));
        if (!string.IsNullOrWhiteSpace(doc.Orchestrator.FallbackModel))
            s.Append("  fallback_model: ").AppendLine(YamlScalar(doc.Orchestrator.FallbackModel));

        if (multi)
        {
            s.AppendLine("steps:");
            foreach (var step in doc.Steps)
            {
                s.Append("  - skill: ").AppendLine(YamlScalar(step.SkillId ?? ""));
                if (!string.IsNullOrWhiteSpace(step.UserMessage))
                    s.Append("    user_message: ").AppendLine(YamlScalar(step.UserMessage));
                if (step.ContinueOnError)
                    s.AppendLine("    continue_on_error: true");
                if (step.UsePreviousResult)
                    s.AppendLine("    use_previous_result: true");
                if (!string.IsNullOrWhiteSpace(step.Label))
                    s.Append("    label: ").AppendLine(YamlScalar(step.Label));
                if (step.Parameters.Count > 0)
                    s.Append("    parameters_json: ").AppendLine(YamlScalar(JsonSerializer.Serialize(step.Parameters)));
            }
        }
        else
        {
            var single = doc.Steps.Count == 1
                ? new WorkflowExecuteSkill
                {
                    Id = doc.Steps[0].SkillId,
                    UserMessage = doc.Steps[0].UserMessage,
                    Parameters = doc.Steps[0].Parameters
                }
                : doc.ExecuteSkill;

            s.AppendLine("execute_skill:");
            s.Append("  id: ").AppendLine(YamlScalar(single.Id ?? ""));
            if (!string.IsNullOrWhiteSpace(single.UserMessage))
                s.Append("  user_message: ").AppendLine(YamlScalar(single.UserMessage));
        }

        s.AppendLine("calendar:");
        s.Append("  project: ").AppendLine(doc.Calendar.Project ? "true" : "false");
        if (!string.IsNullOrWhiteSpace(doc.Calendar.Title))
            s.Append("  title: ").AppendLine(YamlScalar(doc.Calendar.Title));
        s.Append("  color: ").AppendLine(YamlScalar(doc.Calendar.Color ?? "#7c3aed"));
        return s.ToString();
    }

    public static string StepSummary(WorkflowDocument doc)
    {
        if (doc.Steps.Count > 0)
        {
            var names = doc.Steps
                .Select(s => s.SkillId)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .ToList();
            return names.Count == 0 ? "?" : string.Join(" → ", names);
        }

        return doc.ExecuteSkill.Id;
    }

    public static string? Validate(WorkflowDocument doc)
    {
        if (string.IsNullOrWhiteSpace(doc.Id) || !IsValidId(doc.Id))
            return "Workflow id is required (lowercase letters, numbers, hyphens).";

        if (doc.Steps.Count > 0)
        {
            for (var i = 0; i < doc.Steps.Count; i++)
            {
                if (string.IsNullOrWhiteSpace(doc.Steps[i].SkillId))
                    return $"steps[{i}].skill is required.";
            }
        }
        else if (string.IsNullOrWhiteSpace(doc.ExecuteSkill.Id))
        {
            return "execute_skill.id (skill name) is required.";
        }

        var t = (doc.Trigger.Type ?? "manual").ToLowerInvariant();
        if (t is "cron" && string.IsNullOrWhiteSpace(doc.Trigger.Expression))
            return "trigger.expression is required for cron workflows.";
        return null;
    }

    private static bool ParseBool(string? v, bool defaultValue)
    {
        if (string.IsNullOrWhiteSpace(v)) return defaultValue;
        if (bool.TryParse(v, out var b)) return b;
        if (v is "1" or "yes" or "on") return true;
        if (v is "0" or "no" or "off") return false;
        return defaultValue;
    }

    private static string Unquote(string s)
    {
        if (s.Length >= 2 && ((s[0] == '"' && s[^1] == '"') || (s[0] == '\'' && s[^1] == '\'')))
            return s[1..^1].Replace("\\\"", "\"").Replace("\\\\", "\\");
        // strip inline comments for simple scalars
        var hash = s.IndexOf(" #", StringComparison.Ordinal);
        if (hash > 0) s = s[..hash].Trim();
        return s;
    }

    private static string YamlScalar(string value)
    {
        if (string.IsNullOrEmpty(value)) return "\"\"";
        if (value.Contains(':') || value.Contains('#') || value.Contains('"') || value.Contains(' '))
            return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        return value;
    }
}
