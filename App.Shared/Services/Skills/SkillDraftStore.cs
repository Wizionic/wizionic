using System.Text.Json;
using App.Core.Skills;
using App.Core.Sync;

namespace App.Shared.Services.Skills;

/// <summary>Local-only chat-created skill drafts.</summary>
public abstract class SkillDraftStoreBase : ISkillDraftStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    private readonly List<SkillDraft> _drafts = new();
    private readonly object _lock = new();

    public event Action? Changed;

    public virtual async Task LoadAsync(CancellationToken ct = default)
    {
        var json = await ReadJsonAsync(ct);
        lock (_lock)
        {
            _drafts.Clear();
            if (string.IsNullOrWhiteSpace(json))
                return;

            try
            {
                var list = JsonSerializer.Deserialize<List<SkillDraft>>(json, JsonOpts);
                if (list is not null)
                    _drafts.AddRange(list.Where(d => !string.IsNullOrWhiteSpace(d.Name)));
            }
            catch
            {
                // corrupt → start empty
            }
        }
    }

    public IReadOnlyList<SkillDraft> List()
    {
        lock (_lock)
            return _drafts.OrderByDescending(d => d.CreatedAtUtc).ToList();
    }

    public SkillDraft? Get(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;

        lock (_lock)
        {
            return _drafts.FirstOrDefault(d =>
                d.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        }
    }

    public async Task AddAsync(SkillDraft draft, CancellationToken ct = default)
    {
        if (draft is null || string.IsNullOrWhiteSpace(draft.Name))
            return;

        lock (_lock)
        {
            _drafts.RemoveAll(d => d.Id.Equals(draft.Id, StringComparison.OrdinalIgnoreCase));
            _drafts.Add(draft);
        }

        await PersistAsync(ct);
        Changed?.Invoke();
    }

    public async Task UpdateAsync(SkillDraft draft, CancellationToken ct = default)
    {
        if (draft is null || string.IsNullOrWhiteSpace(draft.Id))
            return;

        lock (_lock)
        {
            var idx = _drafts.FindIndex(d => d.Id.Equals(draft.Id, StringComparison.OrdinalIgnoreCase));
            if (idx < 0)
                _drafts.Add(draft);
            else
                _drafts[idx] = draft;
        }

        await PersistAsync(ct);
        Changed?.Invoke();
    }

    public async Task ReplaceAllAsync(IEnumerable<SkillDraft> drafts, CancellationToken ct = default)
    {
        lock (_lock)
        {
            _drafts.Clear();
            foreach (var draft in drafts ?? Enumerable.Empty<SkillDraft>())
            {
                if (draft is null || string.IsNullOrWhiteSpace(draft.Name) ||
                    string.IsNullOrWhiteSpace(draft.Markdown))
                {
                    continue;
                }
                _drafts.Add(draft);
            }
        }

        await PersistAsync(ct);
        Changed?.Invoke();
    }

    private async Task PersistAsync(CancellationToken ct)
    {
        string json;
        lock (_lock)
            json = JsonSerializer.Serialize(_drafts, JsonOpts);
        await WriteJsonAsync(json, ct);
    }

    protected abstract Task<string?> ReadJsonAsync(CancellationToken ct);
    protected abstract Task WriteJsonAsync(string json, CancellationToken ct);
}

public sealed class PreferencesSkillDraftStore : SkillDraftStoreBase
{
    public const string StorageKey = "app-skill-drafts-v1";

    private readonly ISyncPreferencesStore _prefs;

    public PreferencesSkillDraftStore(ISyncPreferencesStore prefs)
    {
        _prefs = prefs ?? throw new ArgumentNullException(nameof(prefs));
    }

    protected override Task<string?> ReadJsonAsync(CancellationToken ct) =>
        _prefs.GetStringAsync(StorageKey, ct);

    protected override Task WriteJsonAsync(string json, CancellationToken ct) =>
        _prefs.SetStringAsync(StorageKey, json, ct);
}

public sealed class NullSkillDraftStore : ISkillDraftStore
{
    public static readonly NullSkillDraftStore Instance = new();

    public event Action? Changed;

    public Task LoadAsync(CancellationToken ct = default) => Task.CompletedTask;
    public IReadOnlyList<SkillDraft> List() => Array.Empty<SkillDraft>();
    public SkillDraft? Get(string id) => null;
    public Task AddAsync(SkillDraft draft, CancellationToken ct = default) => Task.CompletedTask;
    public Task UpdateAsync(SkillDraft draft, CancellationToken ct = default) => Task.CompletedTask;
    public Task ReplaceAllAsync(IEnumerable<SkillDraft> drafts, CancellationToken ct = default) => Task.CompletedTask;
}
