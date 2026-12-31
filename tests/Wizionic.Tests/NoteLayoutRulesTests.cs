using App.Core.Storage;

namespace Wizionic.Tests;

public class NoteLayoutRulesTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("single")]
    [InlineData("unknown")]
    public void Defaults_to_single_column(string? value)
    {
        Assert.Equal(NoteLayoutMode.SingleColumn, NoteLayoutRules.Parse(value));
    }

    [Theory]
    [InlineData("two")]
    [InlineData("TWO")]
    [InlineData(" two ")]
    public void Reads_two_column_preference(string value)
    {
        Assert.Equal(NoteLayoutMode.TwoColumns, NoteLayoutRules.Parse(value));
    }

    [Fact]
    public void Round_trips_storage_values()
    {
        Assert.Equal(NoteLayoutMode.SingleColumn,
            NoteLayoutRules.Parse(NoteLayoutRules.ToStorageValue(NoteLayoutMode.SingleColumn)));
        Assert.Equal(NoteLayoutMode.TwoColumns,
            NoteLayoutRules.Parse(NoteLayoutRules.ToStorageValue(NoteLayoutMode.TwoColumns)));
    }
}
