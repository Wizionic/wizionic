using App.Core.Storage;

namespace App.Maui.Services;

/// <summary>SQLite-backed note image blobs (content-addressed by SHA-256).</summary>
public sealed class SqliteNoteImageBlobStore(SqliteHistoryDatabase db) : INoteImageBlobStore
{
    public Task<NoteImageBlob?> GetAsync(string hash, CancellationToken ct = default) =>
        string.IsNullOrEmpty(hash) ? Task.FromResult<NoteImageBlob?>(null) : db.GetNoteImageBlobAsync(hash, ct);

    public async Task PutAsync(NoteImageBlob blob, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(blob.Hash) || string.IsNullOrEmpty(blob.DataBase64))
            return;
        if (await db.GetNoteImageBlobAsync(blob.Hash, ct) is not null)
            return;
        await db.PutNoteImageBlobAsync(blob, ct);
    }

    public async Task<bool> HasAsync(string hash, CancellationToken ct = default) =>
        await GetAsync(hash, ct) is not null;
}
