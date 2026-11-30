using System.Text.Json;
using App.Core.Skills;
using App.Core.Sync;

namespace App.Shared.Services.Skills;

/// <summary>
/// Local-only policy map. Toggling self-improvement writes here, never to the skill record,
/// so it cannot create a version or be overwritten by skill sync.
/// </summary>
public sealed class PreferencesSkillEditPolicyStore : ISkillEditPolicyStore
{
    public const string StorageKey = "app-skill-edit-policies-v1";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly ISyncPreferencesStore _prefs;
    private readonly Dictionary<string, string> _policies =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    private bool _loaded;

    public event Action? Changed;

    public PreferencesSkillEditPolicyStore(ISyncPreferencesStore prefs)
    {
        _prefs = prefs ?? throw new ArgumentNullException(nameof(prefs));
    }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        lock (_lock)
        {
            if (_loaded) return;
        }

        var json = await _prefs.GetStringAsync(StorageKey, ct);
        lock (_lock)
        {
            _policies.Clear();
            if (!string.IsNullOrWhiteSpace(json))
            {
                try
                {
                    var map = JsonSerializer.Deserialize<Dictionary<string, string>>(json, JsonOpts);
                    if (map is not null)
                    {
                        foreach (var kv in map)
                        {
                            if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                            _policies[kv.Key] = SkillEditPolicy.NormalizeLegacy(kv.Value);
                        }
                    }
                }
                catch
                {
                    // corrupt → start empty
                }
            }
            _loaded = true;
        }
    }

    public string Get(string skillId)
    {
        if (string.IsNullOrWhiteSpace(skillId))
            return SkillEditPolicy.Off;

        lock (_lock)
        {
            return _policies.TryGetValue(skillId, out var policy)
                ? SkillEditPolicy.NormalizeLegacy(policy)
                : SkillEditPolicy.Off;
        }
    }

    public bool Contains(string skillId)
    {
        if (string.IsNullOrWhiteSpace(skillId))
            return false;

        lock (_lock)
            return _policies.ContainsKey(skillId);
    }

    public Task SetAsync(string skillId, string policy, CancellationToken ct = default) =>
        SetManyAsync([new KeyValuePair<string, string>(skillId, policy)], ct);

    public async Task SetManyAsync(
        IEnumerable<KeyValuePair<string, string>> policies,
        CancellationToken ct = default)
    {
        if (policies is null)
            return;

        await EnsureLoadedAsync(ct);

        var changed = false;
        lock (_lock)
        {
            foreach (var kv in policies)
            {
                if (string.IsNullOrWhiteSpace(kv.Key)) continue;
                var policy = SkillEditPolicy.NormalizeLegacy(kv.Value);
                if (_policies.TryGetValue(kv.Key, out var existing) &&
                    string.Equals(existing, policy, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                _policies[kv.Key] = policy;
                changed = true;
            }
        }

        if (!changed)
            return;

        await PersistAsync(ct);
        Changed?.Invoke();
    }

    public IReadOnlyDictionary<string, string> All
    {
        get
        {
            lock (_lock)
                return new Dictionary<string, string>(_policies, StringComparer.OrdinalIgnoreCase);
        }
    }

    private async Task EnsureLoadedAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            if (_loaded) return;
        }

        await LoadAsync(ct);
    }

    private async Task PersistAsync(CancellationToken ct)
    {
        string json;
        lock (_lock)
            json = JsonSerializer.Serialize(_policies, JsonOpts);
        await _prefs.SetStringAsync(StorageKey, json, ct);
    }
}

/// <summary>Host-side no-op (skills run on WASM/MAUI clients).</summary>
public sealed class NullSkillEditPolicyStore : ISkillEditPolicyStore
{
    public static readonly NullSkillEditPolicyStore Instance = new();

    public event Action? Changed;

    public Task LoadAsync(CancellationToken ct = default) => Task.CompletedTask;
    public string Get(string skillId) => SkillEditPolicy.Off;
    public bool Contains(string skillId) => false;
    public Task SetAsync(string skillId, string policy, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetManyAsync(IEnumerable<KeyValuePair<string, string>> policies, CancellationToken ct = default) =>
        Task.CompletedTask;
    public IReadOnlyDictionary<string, string> All => new Dictionary<string, string>();
}
