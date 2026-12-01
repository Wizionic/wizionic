using App.Core.Storage;
using Microsoft.JSInterop;

namespace App.Client.Services;

/// <summary>IndexedDB-backed note image blobs (content-addressed by SHA-256).</summary>
public sealed class WasmNoteImageBlobStore(IJSRuntime js) : INoteImageBlobStore
{
    public async Task<NoteImageBlob?> GetAsync(string hash, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(hash))
            return null;
        var blob = await js.InvokeAsync<NoteImageBlob?>("idbGetNoteBlob", ct, hash);
        return string.IsNullOrEmpty(blob?.DataBase64) ? null : blob;
    }

    public async Task PutAsync(NoteImageBlob blob, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(blob.Hash) || string.IsNullOrEmpty(blob.DataBase64))
            return;
        if (await GetAsync(blob.Hash, ct) is not null)
            return;
        await js.InvokeVoidAsync("idbPutNoteBlob", ct, blob.Hash, blob.ContentType, blob.DataBase64, blob.Size);
    }

    public async Task<bool> HasAsync(string hash, CancellationToken ct = default) =>
        await GetAsync(hash, ct) is not null;
}
