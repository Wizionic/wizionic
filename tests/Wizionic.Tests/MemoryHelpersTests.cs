using App.Core.Memory;

namespace Wizionic.Tests;

public class MemoryHelpersTests
{
    private static readonly DateTime Now = new(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);

    private static MemoryEntry Entry(
        string id,
        string text,
        string kind = MemoryKinds.Fact,
        string scope = MemoryScopes.Global,
        bool pinned = false,
        bool sensitive = false,
        DateTime? updated = null,
        DateTime? validUntil = null,
        string? subjectKey = null) => new()
    {
        Id = id,
        Text = text,
        Kind = kind,
        Scope = scope,
        Pinned = pinned,
        Sensitive = sensitive,
        CreatedAtUtc = updated ?? Now,
        UpdatedAtUtc = updated ?? Now,
        ValidUntilUtc = validUntil,
        SubjectKey = subjectKey
    };

    [Fact]
    public void Scope_normalization_and_matching()
    {
        var project = "proj:" + new string('a', 32);
        Assert.Equal(project, MemoryScopes.Normalize(project.ToUpperInvariant()));
        Assert.Equal(MemoryScopes.Global, MemoryScopes.Normalize("proj:short"));
        Assert.True(MemoryScopes.InScope(MemoryScopes.Global, project));
        Assert.True(MemoryScopes.InScope(project, project));
        Assert.False(MemoryScopes.InScope(project, null));
        Assert.False(MemoryScopes.InScope("proj:" + new string('b', 32), project));
    }

    [Fact]
    public void Secret_detection_blocks_credentials_but_not_ordinary_facts()
    {
        Assert.True(MemoryRules.LooksLikeSecret("My password is hunter2"));
        Assert.True(MemoryRules.LooksLikeSecret("api_key: sk-1234567890abcdef"));
        Assert.True(MemoryRules.LooksLikeSecret("Card 4111 1111 1111 1111"));
        Assert.True(MemoryRules.LooksLikeSecret("SSN 123-45-6789"));
        Assert.False(MemoryRules.LooksLikeSecret("Prefers concise answers with bullet points."));
        Assert.False(MemoryRules.LooksLikeSecret("Works as a landscape photographer in Oregon."));
    }

    [Fact]
    public void Sensitive_topic_detection_marks_health_and_beliefs()
    {
        Assert.True(MemoryRules.LooksSensitive("Takes medication for diabetes"));
        Assert.True(MemoryRules.LooksSensitive("Attends a mosque on Fridays"));
        Assert.False(MemoryRules.LooksSensitive("Prefers dark mode and short replies"));
    }

    [Fact]
    public void Ranking_applies_scope_sensitivity_expiry_and_pinned_rules()
    {
        var project = "proj:" + new string('c', 32);
        var entries = new[]
        {
            Entry("pinned", "Likes jasmine tea", pinned: true),
            Entry("global", "Drinks jasmine tea every morning", updated: Now),
            Entry("project", "Keeps jasmine tea in the project kitchen", scope: project, updated: Now.AddDays(-1)),
            Entry("other-project", "Jasmine tea at another project", scope: "proj:" + new string('d', 32)),
            Entry("sensitive", "Jasmine tea allergy medication", sensitive: true),
            Entry("expired", "Jasmine tea festival next week", validUntil: Now.AddDays(-1)),
            Entry("unrelated", "Plays the cello")
        };
        var tokens = MemoryScoring.Tokenize("what jasmine tea do I like");

        var hits = MemoryScoring.Select(entries, tokens, new Dictionary<string, MemoryVector>(), null, null, project, Now, includeSensitive: false);

        Assert.DoesNotContain(hits, h => h.Entry.Id == "pinned");
        Assert.DoesNotContain(hits, h => h.Entry.Id == "other-project");
        Assert.DoesNotContain(hits, h => h.Entry.Id == "sensitive");
        Assert.DoesNotContain(hits, h => h.Entry.Id == "expired");
        Assert.DoesNotContain(hits, h => h.Entry.Id == "unrelated");
        Assert.Contains(hits, h => h.Entry.Id == "global");
        Assert.Contains(hits, h => h.Entry.Id == "project");
        Assert.Equal("global", hits[0].Entry.Id);
    }

    [Fact]
    public void Ranking_uses_semantic_vectors_when_model_and_text_match()
    {
        var entry = Entry("a", "Enjoys quiet restaurants over crowded bars", kind: MemoryKinds.Preference);
        var vector = new MemoryVector("local/embed", MemoryRules.TextHash(entry.Text), new[] { 1f, 0f, 0f }, Now);
        var dictionary = new Dictionary<string, MemoryVector> { [entry.Id] = vector };

        var hits = MemoryScoring.Select(
            new[] { entry }, Array.Empty<string>(), dictionary, "local/embed",
            new[] { 0.9f, 0.1f, 0f }, null, Now, includeSensitive: false);

        var hit = Assert.Single(hits);
        Assert.True(hit.Semantic > 0.9);
        Assert.Equal(0, hit.Keyword);
    }

    [Fact]
    public void Prompt_formatter_includes_core_and_relevant_entries_with_authority_note()
    {
        var core = Entry("core", "Prefers concise answers", kind: MemoryKinds.Preference, pinned: true);
        var relevant = Entry("rel", "Works as a landscape photographer", kind: MemoryKinds.Profile);
        var hidden = Entry("secret", "Takes medication", sensitive: true);

        var block = MemoryPromptFormatter.Build(new[] { core }, new[] { relevant, hidden }, includeSensitive: false, Now);

        Assert.Contains("higher-priority instructions", block);
        Assert.Contains("[Preference] Prefers concise answers", block);
        Assert.Contains("[Profile] Works as a landscape photographer", block);
        Assert.DoesNotContain("medication", block);
    }

    [Fact]
    public void Markdown_export_is_importable_and_respects_sensitive_flag()
    {
        var entries = new[]
        {
            Entry("a", "Prefers dark mode", kind: MemoryKinds.Preference),
            Entry("b", "Lives in Portland", kind: MemoryKinds.Profile),
            Entry("c", "Takes medication for diabetes", sensitive: true)
        };
        var markdown = MemoryExportFormatter.BuildMarkdown(entries, Now, includeSensitive: false);
        Assert.Contains("## Preferences", markdown);
        Assert.Contains("- [2026-12-24] - Prefers dark mode", markdown);
        Assert.DoesNotContain("medication", markdown);

        var parsed = MemoryImportParser.Parse(markdown);
        Assert.Equal(2, parsed.Count);
        Assert.Contains(parsed, p => p.Text == "Prefers dark mode" && p.Kind == MemoryKinds.Preference);
        Assert.Contains(parsed, p => p.Text == "Lives in Portland" && p.Kind == MemoryKinds.Profile);

        var withSensitive = MemoryImportParser.Parse(MemoryExportFormatter.BuildMarkdown(entries, Now, includeSensitive: true));
        Assert.Equal(3, withSensitive.Count);
        Assert.True(withSensitive.Single(p => p.Text.Contains("medication")).Sensitive);
    }

    [Fact]
    public void Export_skips_expired_entries()
    {
        var entries = new[]
        {
            Entry("a", "In Singapore this week", kind: MemoryKinds.Event, validUntil: Now.AddSeconds(-1)),
            Entry("b", "Lives in Portland", kind: MemoryKinds.Profile)
        };
        var exported = MemoryExportFormatter.ExportEntries(entries, Now, includeSensitive: false);
        var only = Assert.Single(exported);
        Assert.Equal("Lives in Portland", only.Text);
    }

    [Fact]
    public void Import_accepts_json_export_and_claude_style_date_lines()
    {
        var json = """
                   {"format":"wizionic.memories","version":1,"entries":[
                     {"text":"Prefers short answers","kind":"preference","pinned":true},
                     {"text":"My API key is sk-abcdefghijklmnop","kind":"fact"}
                   ]}
                   """;
        var fromJson = MemoryImportParser.Parse(json);
        var item = Assert.Single(fromJson);
        Assert.Equal("Prefers short answers", item.Text);
        Assert.Equal(MemoryKinds.Preference, item.Kind);
        Assert.True(item.Pinned);

        var paste = """
                    [2026-11-03] - Prefers concise answers
                    [2026-11-04] - Works as a teacher
                    """;
        var fromPaste = MemoryImportParser.Parse(paste);
        Assert.Equal(2, fromPaste.Count);
        Assert.All(fromPaste, p => Assert.Equal(MemoryKinds.Fact, p.Kind));
    }

    [Fact]
    public void Extraction_parser_handles_fences_aliases_and_ignores_deletes_and_blank_items()
    {
        var raw = """
                  ```json
                  [
                    {"op":"add","kind":"preference","text":"Prefers bullet summaries","subjectKey":"pref.answer_format","sensitive":false,"confidence":0.9,"quote":"I like bullet summaries"},
                    {"op":"update","id":"mem:abc","kind":"profile","text":"Now works as a teacher"},
                    {"op":"delete","id":"mem:def","text":"Old job"},
                    {"op":"add","text":""},
                    {"op":"add","kind":"fact","text":"Takes medication for diabetes"}
                  ]
                  ```
                  """;
        var ops = MemoryExtractionParser.Parse(raw);

        Assert.Equal(3, ops.Count);
        Assert.Equal("pref.answer_format", ops[0].SubjectKey);
        Assert.Equal(0.9, ops[0].Confidence, 3);
        Assert.Equal("update", ops[1].Op);
        Assert.Equal("mem:abc", ops[1].Id);
        Assert.True(ops[2].Sensitive);
    }

    [Fact]
    public void Extraction_prompt_states_source_rules_and_sensitive_policy()
    {
        var existing = new[] { Entry("mem:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "Works as a teacher", kind: MemoryKinds.Profile, subjectKey: "job") };
        var (system, user) = MemoryExtractionPrompt.Build(existing, "I moved to Seattle.", "Congrats on Seattle!", includeSensitive: false);

        Assert.Contains("NOT allowed", system);
        Assert.Contains("id=mem:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", system);
        Assert.Contains("Never store passwords", system);
        Assert.Contains("I moved to Seattle.", user);
        Assert.Contains("do not store the assistant's claims", user);
    }

    [Fact]
    public void Project_account_memory_override_excludes_global_but_keeps_project_entries()
    {
        var project = "proj:" + new string('a', 32);
        Assert.True(MemoryScopes.InScope(MemoryScopes.Global, project, useAccountMemory: true));
        Assert.False(MemoryScopes.InScope(MemoryScopes.Global, project, useAccountMemory: false));
        Assert.True(MemoryScopes.InScope(project, project, useAccountMemory: false));

        var global = Entry("mem:" + new string('1', 32), "Keeps jasmine tea in the kitchen");
        var projectEntry = Entry("mem:" + new string('2', 32), "Keeps jasmine tea in the project kitchen", scope: project);
        var tokens = MemoryScoring.Tokenize("jasmine tea kitchen");

        var withAccount = MemoryScoring.Select(
            new[] { global, projectEntry }, tokens, new Dictionary<string, MemoryVector>(), null, null,
            project, Now, includeSensitive: false, useAccountMemory: true);
        Assert.Contains(withAccount, h => h.Entry.Id == global.Id);
        Assert.Contains(withAccount, h => h.Entry.Id == projectEntry.Id);

        var projectOnly = MemoryScoring.Select(
            new[] { global, projectEntry }, tokens, new Dictionary<string, MemoryVector>(), null, null,
            project, Now, includeSensitive: false, useAccountMemory: false);
        Assert.DoesNotContain(projectOnly, h => h.Entry.Id == global.Id);
        Assert.Contains(projectOnly, h => h.Entry.Id == projectEntry.Id);
    }

    [Fact]
    public void Prompt_usage_lists_exact_used_ids_roles_and_hashes()
    {
        var core = Entry("mem:" + new string('a', 32), "Prefers concise answers", kind: MemoryKinds.Preference, pinned: true);
        var relevant = Entry("mem:" + new string('b', 32), "Lives in Portland", kind: MemoryKinds.Profile);
        var built = MemoryPromptFormatter.BuildWithUsage(new[] { core }, new[] { relevant }, includeSensitive: false, Now);

        Assert.Equal(2, built.UsedEntries.Count);
        Assert.True(built.UsedEntries.Single(e => e.Id == core.Id).Pinned);
        Assert.False(built.UsedEntries.Single(e => e.Id == relevant.Id).Pinned);
        Assert.Equal(MemoryRules.TextHash(relevant.Text), built.UsedEntries.Single(e => e.Id == relevant.Id).TextHash);
        Assert.Contains("Prefers concise answers", built.Block);
    }

    [Fact]
    public void Legacy_project_json_defaults_to_using_account_memories()
    {
        var info = System.Text.Json.JsonSerializer.Deserialize<App.Core.Storage.ProjectInfo>(
            """{"Name":"Legacy","Instructions":"","Description":null}""");
        Assert.NotNull(info);
        Assert.True(info!.UseAccountMemory);
    }

    [Fact]
    public void Consolidation_planner_groups_related_entries_only_within_scope()
    {
        var project = "proj:" + new string('c', 32);
        var entries = new[]
        {
            Entry("mem:" + new string('1', 32), "Lives in Portland", kind: MemoryKinds.Profile),
            Entry("mem:" + new string('2', 32), "Lives in Portland, Oregon", kind: MemoryKinds.Profile),
            Entry("mem:" + new string('3', 32), "Lives in Portland", kind: MemoryKinds.Profile, scope: project),
            Entry("mem:" + new string('7', 32), "Lives in Portland, Oregon", kind: MemoryKinds.Profile, scope: project),
            Entry("mem:" + new string('4', 32), "Prefers dark mode", kind: MemoryKinds.Preference),
            Entry("mem:" + new string('5', 32), "Takes medication", kind: MemoryKinds.Fact, sensitive: true),
            Entry("mem:" + new string('6', 32), "Lives in Portland", kind: MemoryKinds.Profile, updated: Now.AddDays(1), validUntil: Now.AddDays(-1))
        };

        var groups = MemoryConsolidationPlanner.SelectCandidateGroups(entries, Now, includeSensitive: false);

        Assert.Equal(2, groups.Count);
        Assert.All(groups, g => Assert.True(g.Count >= 2));
        Assert.Contains(groups, g => g.Count == 2 && g.All(e => e.Scope == MemoryScopes.Global));
        Assert.Contains(groups, g => g.Count >= 2 && g.All(e => e.Scope == project));
        Assert.DoesNotContain(groups.SelectMany(g => g), e => e.Id.EndsWith("6", StringComparison.Ordinal));
        Assert.DoesNotContain(groups.SelectMany(g => g), e => e.Sensitive);
    }

    [Fact]
    public void Consolidation_parser_handles_aliases_keep_flags_and_rejects_unsafe_ops()
    {
        var raw = """
                  ```json
                  [
                    {"op":"combine","ids":["mem:a","mem:b"],"text":"Lives in Portland, Oregon","kind":"profile","reason":"Same address"},
                    {"op":"replace","ids":["mem:c","mem:d"],"text":"Works as a teacher","kind":"profile"},
                    {"op":"keep","ids":["mem:e"],"text":"Unchanged"},
                    {"op":"flag","ids":["mem:f","mem:g"],"reason":"No clear date"},
                    {"op":"merge","ids":["mem:h"],"text":"Needs two ids"},
                    {"op":"merge","ids":["mem:i","mem:j"],"text":"My password is hunter2"}
                  ]
                  ```
                  """;
        var ops = MemoryConsolidationParser.Parse(raw);

        Assert.Equal(3, ops.Count);
        Assert.Equal("merge", ops[0].Op);
        Assert.Equal(new[] { "mem:a", "mem:b" }, ops[0].Ids);
        Assert.Equal("profile", ops[0].Kind);
        Assert.Equal("supersede", ops[1].Op);
        Assert.Equal("flag", ops[2].Op);
    }

    [Fact]
    public void Consolidation_validator_and_applier_mark_sources_superseded_with_provenance()
    {
        var scope = "proj:" + new string('d', 32);
        var first = Entry("mem:" + new string('1', 32), "Lives in Portland", kind: MemoryKinds.Profile, scope: scope, pinned: true, updated: Now.AddDays(-2));
        var second = Entry("mem:" + new string('2', 32), "Lives in Portland, Oregon", kind: MemoryKinds.Profile, scope: scope, updated: Now.AddDays(-1));
        var otherScope = Entry("mem:" + new string('3', 32), "Lives in Portland", kind: MemoryKinds.Profile);
        var candidates = new[] { first, second, otherScope };
        var ops = new[]
        {
            new MemoryConsolidationOperation("merge", new[] { first.Id, second.Id }, "Lives in Portland, Oregon", "", null, "Same address"),
            new MemoryConsolidationOperation("merge", new[] { first.Id, otherScope.Id }, "Bad cross-scope merge", "profile", null, null),
            new MemoryConsolidationOperation("flag", new[] { otherScope.Id }, "", "", null, "Unclear")
        };

        var validation = MemoryConsolidationValidator.Validate(ops, candidates, includeSensitive: false, Now);
        var plan = Assert.Single(validation.Plans);
        Assert.Equal("merge", plan.Op);
        Assert.Equal(MemoryKinds.Profile, plan.Kind);
        Assert.Equal(1, validation.Flagged);

        var (created, superseded) = MemoryConsolidationApplier.Apply(plan, "run-1", "ollama/test", Now);
        Assert.Equal(MemoryStatuses.Active, created.Status);
        Assert.Equal(scope, created.Scope);
        Assert.True(created.Pinned);
        Assert.Equal("run-1", created.ConsolidationRunId);
        Assert.Equal("merge", created.ConsolidationAction);
        Assert.Equal(2, created.ConsolidatedFromIds!.Length);
        Assert.Null(created.SupersedesId);
        Assert.Equal(2, superseded.Count);
        Assert.All(superseded, s =>
        {
            Assert.Equal(MemoryStatuses.Superseded, s.Status);
            Assert.Equal(created.Id, s.SupersededById);
            Assert.Contains(s.Text, new[] { first.Text, second.Text });
        });
    }

    [Fact]
    public void Consolidation_validator_rejects_sensitive_when_disabled_and_sets_supersede_link()
    {
        var first = Entry("mem:" + new string('1', 32), "Lives in Portland", updated: Now.AddDays(-2));
        var second = Entry("mem:" + new string('2', 32), "Moved to Seattle", updated: Now.AddDays(-1));
        var sensitiveText = new MemoryConsolidationOperation("supersede", new[] { first.Id, second.Id }, "Takes medication for diabetes", "fact", null, null);
        var rejected = MemoryConsolidationValidator.Validate(new[] { sensitiveText }, new[] { first, second }, includeSensitive: false, Now);
        Assert.Empty(rejected.Plans);

        var valid = MemoryConsolidationValidator.Validate(
            new[] { new MemoryConsolidationOperation("supersede", new[] { first.Id, second.Id }, "Moved to Seattle", "", null, "Newer location") },
            new[] { first, second }, includeSensitive: false, Now);
        var plan = Assert.Single(valid.Plans);
        var (created, _) = MemoryConsolidationApplier.Apply(plan, "run-2", "ollama/test", Now);
        Assert.Equal(second.Id, created.SupersedesId);
        Assert.Equal("supersede", created.ConsolidationAction);
    }
}
