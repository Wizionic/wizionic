using App.Core.Storage;

namespace Wizionic.Tests;

public class NoteOrderingTests
{
    private static ChatMessage Entry(string id, int? position = null) =>
        new(Content: id, ItemId: id, NotePosition: position);

    [Fact]
    public void Legacy_entries_without_positions_keep_their_order()
    {
        var entries = new[] { Entry("a"), Entry("b"), Entry("c") };

        Assert.Equal(new[] { "a", "b", "c" },
            NoteSyncMerger.OrderForDisplay(entries).Select(e => e.ItemId!));
    }

    [Fact]
    public void Positioned_entries_sort_by_local_position()
    {
        var entries = new[] { Entry("a", 2), Entry("b", 0), Entry("c", 1) };

        Assert.Equal(new[] { "b", "c", "a" },
            NoteSyncMerger.OrderForDisplay(entries).Select(e => e.ItemId!));
    }

    [Fact]
    public void Unpositioned_entries_follow_positioned_entries_in_original_order()
    {
        var entries = new[] { Entry("a", 1), Entry("b"), Entry("c", 0), Entry("d") };

        Assert.Equal(new[] { "c", "a", "b", "d" },
            NoteSyncMerger.OrderForDisplay(entries).Select(e => e.ItemId!));
    }

    [Fact]
    public void Local_position_update_survives_merge()
    {
        var first = Entry("first", 0);
        var second = Entry("second", 1);
        var local = new[] { first, second };
        var incoming = new[]
        {
            second with { NotePosition = 0, NotePositionClock = 10 },
            first with { NotePosition = 1, NotePositionClock = 10 }
        };

        var result = NoteSyncMerger.Merge(local, incoming, preferIncoming: true);

        Assert.Empty(result.Conflicts);
        Assert.Equal(new[] { "second", "first" },
            result.Entries.Select(e => e.ItemId!));
    }

    [Fact]
    public void Remote_merge_preserves_local_order()
    {
        var first = Entry("first", 0);
        var second = Entry("second", 1);
        var local = new[] { first, second };
        var remote = new[]
        {
            second with { NotePosition = 0 },
            first with { NotePosition = 1 }
        };

        var result = NoteSyncMerger.Merge(local, remote);

        Assert.Empty(result.Conflicts);
        Assert.Equal(new[] { "first", "second" },
            result.Entries.Select(e => e.ItemId!));
    }
}
