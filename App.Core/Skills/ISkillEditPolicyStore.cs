namespace App.Core.Skills;

/// <summary>
/// Per-skill self-improvement policy. Kept out of <see cref="SkillRecord"/> so toggling
/// it never creates a version or changes the synced skill file.
/// </summary>
public interface ISkillEditPolicyStore
{
    Task LoadAsync(CancellationToken ct = default);

    /// <summary>Returns <see cref="SkillEditPolicy.Off"/> when the skill has no entry.</summary>
    string Get(string skillId);

    bool Contains(string skillId);

    Task SetAsync(string skillId, string policy, CancellationToken ct = default);

    /// <summary>Seed many policies in one write (migration / import).</summary>
    Task SetManyAsync(IEnumerable<KeyValuePair<string, string>> policies, CancellationToken ct = default);

    IReadOnlyDictionary<string, string> All { get; }

    event Action? Changed;
}
