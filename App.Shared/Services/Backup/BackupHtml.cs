using System.Text;

namespace App.Shared.Services.Backup;

/// <summary>Self-contained HTML pages for browsing a backup without Wizionic.</summary>
public static class BackupHtml
{
    public static string Encode(string? value) =>
        System.Net.WebUtility.HtmlEncode(value ?? "");

    public static string Page(string title, string body, string? subtitle = null)
    {
        var sb = new StringBuilder(body.Length + 2048);
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"en\"><head>");
        sb.AppendLine("<meta charset=\"utf-8\">");
        sb.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1.0\">");
        sb.Append("<title>").Append(Encode(title)).AppendLine("</title>");
        sb.AppendLine("<style>");
        sb.AppendLine("  :root { color-scheme: light dark; }");
        sb.AppendLine("  body { font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, Helvetica, Arial, sans-serif; max-width: 960px; margin: 40px auto; padding: 0 20px; color: #1a1a1a; background: #fff; line-height: 1.55; }");
        sb.AppendLine("  h1 { border-bottom: 2px solid #2563eb; padding-bottom: 8px; color: #1e3a5f; }");
        sb.AppendLine("  h2 { margin-top: 36px; color: #2563eb; border-bottom: 1px solid #dbeafe; padding-bottom: 4px; }");
        sb.AppendLine("  h3 { margin: 1.2rem 0 .4rem; }");
        sb.AppendLine("  a { color: #1d4ed8; }");
        sb.AppendLine("  .lead { color: #5f6368; margin: -.4rem 0 1.2rem; }");
        sb.AppendLine("  .meta { font-size: .78rem; color: #64748b; margin-bottom: .4rem; }");
        sb.AppendLine("  .muted { color: #64748b; }");
        sb.AppendLine("  .note-entry { background: #f8fafc; border: 1px solid #e2e8f0; border-radius: 8px; padding: 14px 16px; margin: 14px 0; }");
        sb.AppendLine("  .note-entry p { margin: 0 0 8px; }");
        sb.AppendLine("  .note-entry img, .note-entry video { max-width: 100%; height: auto; border-radius: 4px; }");
        sb.AppendLine("  audio { max-width: 100%; }");
        sb.AppendLine("  table { border-collapse: collapse; width: 100%; margin: .6rem 0 1rem; }");
        sb.AppendLine("  th, td { border: 1px solid #e2e8f0; padding: .4rem .55rem; text-align: left; vertical-align: top; }");
        sb.AppendLine("  th { background: #f1f5f9; }");
        sb.AppendLine("  .warning { border-left: 4px solid #f59e0b; background: #fffbeb; padding: .7rem .9rem; border-radius: 6px; margin: 1rem 0; }");
        sb.AppendLine("  .toc a { text-decoration: none; }");
        sb.AppendLine("  details { margin: .4rem 0; }");
        sb.AppendLine("  code { background: #f1f5f9; padding: .1rem .3rem; border-radius: 4px; }");
        sb.AppendLine("  @media (prefers-color-scheme: dark) {");
        sb.AppendLine("    body { color: #e5e7eb; background: #0f172a; }");
        sb.AppendLine("    h1, h2 { color: #93c5fd; } h1 { border-color: #60a5fa; } h2 { border-color: #1e3a8a; }");
        sb.AppendLine("    a { color: #93c5fd; } .meta, .muted, .lead { color: #94a3b8; }");
        sb.AppendLine("    .note-entry, th, td { background: #111827; border-color: #334155; }");
        sb.AppendLine("    th { background: #1e293b; } .warning { background: #1f2937; border-color: #f59e0b; }");
        sb.AppendLine("    code { background: #1e293b; }");
        sb.AppendLine("  }");
        sb.AppendLine("</style>");
        sb.AppendLine("</head><body>");
        sb.Append("<h1>").Append(Encode(title)).AppendLine("</h1>");
        if (!string.IsNullOrWhiteSpace(subtitle))
            sb.Append("<p class=\"lead\">").Append(Encode(subtitle)).AppendLine("</p>");
        sb.AppendLine(body);
        sb.AppendLine("</body></html>");
        return sb.ToString();
    }

    public static string MetaLine(DateTimeOffset? created, int items, long bytes, string? extra = null)
    {
        var parts = new List<string>
        {
            created is null ? "No date" : created.Value.ToLocalTime().ToString("MMM d, yyyy HH:mm"),
            $"{items} item{(items == 1 ? "" : "s")}",
            BackupPaths.Bytes(bytes)
        };
        if (!string.IsNullOrWhiteSpace(extra))
            parts.Add(extra);
        return string.Join(" · ", parts);
    }
}
