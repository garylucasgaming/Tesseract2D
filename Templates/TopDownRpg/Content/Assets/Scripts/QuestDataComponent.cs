#nullable enable
using Engine.Core.ECS.Components;

/// <summary>
/// Database row describing a quest objective and its reward row. Rows live in
/// <c>Quests.database</c>; <see cref="QuestTracker"/> resolves the active row
/// by name and grants the reward on completion.
/// </summary>
public class QuestDataComponent : DataComponent
{
    public override string DisplayName { get; set; } = "New Quest";

    public string Title { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    /// <summary>"Collect" or "Defeat".</summary>
    public string ObjectiveType { get; set; } = "Collect";

    public string TargetName { get; set; } = string.Empty;

    public int RequiredCount { get; set; } = 1;

    public string RewardDatabase { get; set; } = string.Empty;

    public string RewardRow { get; set; } = string.Empty;
}
