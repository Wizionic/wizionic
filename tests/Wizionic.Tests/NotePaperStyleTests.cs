using App.Core.Storage;
using App.Shared.Services;

namespace Wizionic.Tests;

public class NotePaperStyleTests
{
    [Fact]
    public void Normalizes_supported_hex_colors()
    {
        Assert.Equal("#aabbcc", NotePaperStyle.NormalizeColor("#ABC"));
        Assert.Equal("#a1b2c3", NotePaperStyle.NormalizeColor(" #A1B2C3 "));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("red")]
    [InlineData("url(javascript:alert(1))")]
    [InlineData("#12")]
    [InlineData("#gggggg")]
    public void Rejects_missing_or_unsafe_colors(string? value)
    {
        Assert.Null(NotePaperStyle.NormalizeColor(value));
        Assert.Equal("", NotePaperStyle.CssVariables(value));
    }

    [Fact]
    public void Custom_paper_gets_readable_theme_independent_variables()
    {
        var light = NotePaperStyle.CssVariables("#ffffff");
        var dark = NotePaperStyle.CssVariables("#000000");

        Assert.Contains("--note-paper:#ffffff", light);
        Assert.Contains("--note-ink:#1f2a37", light);
        Assert.Contains("--note-color-scheme:light", light);
        Assert.Contains("--note-paper:#000000", dark);
        Assert.Contains("--note-ink:#f8fafc", dark);
        Assert.Contains("--note-color-scheme:dark", dark);
    }

    [Fact]
    public void Background_change_preserves_text_and_stamps_the_change()
    {
        var timestamp = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var original = new ChatMessage(Content: "hello", ItemId: "entry-1", Timestamp: timestamp);
        var changed = ChatMessageHelper.SetNoteBackground(original, "#ABC", new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));

        Assert.Equal("hello", changed.Content);
        Assert.Equal("#aabbcc", changed.NoteBackgroundColor);
        Assert.Equal(timestamp, changed.Timestamp);
        Assert.Equal(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc).Ticks, changed.NoteBackgroundChangedTicks);
        Assert.Throws<ArgumentException>(() => ChatMessageHelper.SetNoteBackground(original, "not-a-color"));
    }

    [Fact]
    public void Background_only_change_updates_the_entry_revision()
    {
        var original = new ChatMessage(Content: "hello", ItemId: "entry-1");
        var changed = original with { NoteBackgroundColor = "#ffffff" };

        Assert.NotEqual(SyncFingerprint.ForEntry(original), SyncFingerprint.ForEntry(changed));
    }

    [Fact]
    public void Color_only_merge_does_not_create_a_text_conflict()
    {
        var timestamp = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var older = new ChatMessage(Content: "hello", ItemId: "entry-1", Timestamp: timestamp,
            ModifiedAt: timestamp, NoteBackgroundColor: "#ffffff", NoteBackgroundChangedTicks: 100);
        var newer = older with
        {
            ModifiedAt = timestamp.AddMinutes(1),
            NoteBackgroundColor = "#000000",
            NoteBackgroundChangedTicks = 200
        };

        var result = NoteSyncMerger.Merge([older], [newer]);

        Assert.Empty(result.Conflicts);
        var entry = Assert.Single(result.Entries);
        Assert.Equal("#000000", entry.NoteBackgroundColor);
        Assert.Equal(200, entry.NoteBackgroundChangedTicks);
    }

    [Fact]
    public void Newer_theme_reset_wins_over_an_older_custom_color()
    {
        var timestamp = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var older = new ChatMessage(Content: "hello", ItemId: "entry-1", Timestamp: timestamp,
            ModifiedAt: timestamp, NoteBackgroundColor: "#ffffff", NoteBackgroundChangedTicks: 100);
        var reset = older with
        {
            ModifiedAt = timestamp.AddMinutes(1),
            NoteBackgroundColor = null,
            NoteBackgroundChangedTicks = 200
        };

        var result = NoteSyncMerger.Merge([older], [reset]);

        Assert.Empty(result.Conflicts);
        var entry = Assert.Single(result.Entries);
        Assert.Null(entry.NoteBackgroundColor);
        Assert.Equal(200, entry.NoteBackgroundChangedTicks);
    }

    [Fact]
    public void Background_metadata_round_trips_through_note_sync_payload()
    {
        var entry = new ChatMessage(Content: "hello", ItemId: "entry-1",
            NoteBackgroundColor: "#ABC", NoteBackgroundChangedTicks: 123);
        var payload = NoteSyncPayload.Serialize("note-1", "Notebook", [entry]);

        var restored = NoteSyncPayload.Deserialize(payload);
        var restoredEntry = Assert.Single(restored!.Entries);
        Assert.Equal("#ABC", restoredEntry.NoteBackgroundColor);
        Assert.Equal(123, restoredEntry.NoteBackgroundChangedTicks);
    }

    [Fact]
    public void Equivalent_hex_colors_have_the_same_revision()
    {
        var original = new ChatMessage(Content: "hello", ItemId: "entry-1");
        var shortForm = original with { NoteBackgroundColor = "#ABC" };
        var fullForm = original with { NoteBackgroundColor = "#aabbcc" };

        Assert.Equal(SyncFingerprint.ForEntry(shortForm), SyncFingerprint.ForEntry(fullForm));
    }

    [Fact]
    public void Plain_text_copy_handles_html_and_markdown()
    {
        Assert.Equal("Hello world", NoteContentFormatter.ToPlainText("<p>Hello <strong>world</strong></p>", "html"));
        Assert.Equal("Hello world", NoteContentFormatter.ToPlainText("**Hello** world", "markdown"));
        Assert.Equal("", NoteContentFormatter.ToPlainText(null, "html"));
    }
}
