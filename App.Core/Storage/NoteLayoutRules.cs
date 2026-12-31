namespace App.Core.Storage;

public enum NoteLayoutMode
{
    SingleColumn,
    TwoColumns
}

/// <summary>Normalizes the device-local Notes layout preference.</summary>
public static class NoteLayoutRules
{
    public const string SingleStorageValue = "single";
    public const string TwoColumnsStorageValue = "two";

    public static NoteLayoutMode Parse(string? value) =>
        string.Equals(value?.Trim(), TwoColumnsStorageValue, StringComparison.OrdinalIgnoreCase)
            ? NoteLayoutMode.TwoColumns
            : NoteLayoutMode.SingleColumn;

    public static string ToStorageValue(NoteLayoutMode mode) =>
        mode == NoteLayoutMode.TwoColumns ? TwoColumnsStorageValue : SingleStorageValue;
}
