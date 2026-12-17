#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;

/// <summary>
/// Quest state machine and HUD presenter living on the "Game" entity.
/// <see cref="AcceptQuest"/> (wired from dialogue graph onEnter) binds the
/// configured <see cref="QuestDataComponent"/> row; collect/defeat
/// notifications advance progress and <see cref="Complete"/> grants the
/// RewardDatabase/RewardRow once via the hero, mirroring all state into
/// <see cref="RpgRunState"/> so it survives scene changes.
/// </summary>
public class QuestTracker : ScriptComponent
{
    public string QuestDatabaseName = "Quests";
    public string QuestRowName = "TheSunSigil";
    public GameObject? CompleteSfx;

    public QuestDataComponent? ActiveQuest => _activeQuest;
    public int Progress => _progress;
    public new bool IsActive => _isActive;
    public bool IsComplete => _isComplete;
    public bool RewardGranted => _rewardGranted;

    private QuestDataComponent? _activeQuest;
    private int _progress;
    private bool _isActive;
    private bool _isComplete;
    private bool _rewardGranted;
    private bool _initialized;

    public override void Start()
    {
        ActivateBaseScript();
        _initialized = true;
        RestoreFromRunState();
        UpdateQuestLabel();
    }

    private void EnsureInitialized()
    {
        if (_initialized)
            return;

        ActivateBaseScript();
        _initialized = true;
        RestoreFromRunState();
        UpdateQuestLabel();
    }

    // QuestTracker.IsActive reports quest state (read-only API), shadowing
    // ScriptComponent.IsActive. Ensure the underlying script activation is on
    // so the script system also runs Update when this component is used at runtime.
    private void ActivateBaseScript()
    {
        var baseScript = (ScriptComponent)this;
        if (!baseScript.IsActive)
            baseScript.IsActive = true;
    }

    private void RestoreFromRunState()
    {
        _activeQuest = null;
        _progress = 0;
        _isActive = false;
        _isComplete = false;
        _rewardGranted = false;

        string savedRow = RpgRunState.ActiveQuestRow;
        if (string.IsNullOrWhiteSpace(savedRow))
            return;

        _activeQuest = ResolveQuestRow(savedRow);
        if (_activeQuest == null)
            return;

        _progress = RpgRunState.QuestProgress;
        _isComplete = RpgRunState.QuestCompleted;
        _rewardGranted = RpgRunState.QuestRewardClaimed;
        _isActive = !_isComplete && !_rewardGranted;
    }

    /// <summary>Dialogue-graph onEnter target: accepts the configured quest (progress reset only on first accept).</summary>
    public void AcceptQuest()
    {
        EnsureInitialized();
        var row = ResolveQuestRow(QuestRowName);
        if (row == null)
            return;

        bool sameQuest = _activeQuest != null &&
                         string.Equals(_activeQuest.DisplayName, row.DisplayName, StringComparison.OrdinalIgnoreCase);

        _activeQuest = row;
        if (!sameQuest)
        {
            _progress = 0;
            _isComplete = false;
            _rewardGranted = false;
            _isActive = true;
        }
        else if (!_isComplete && !_rewardGranted)
        {
            _isActive = true;
        }

        PersistToRunState();
        UpdateQuestLabel();
    }

    /// <summary>Called when a relic is collected; advances a matching Collect objective.</summary>
    public void NotifyCollected(string relicRowName)
    {
        NotifyObjective("Collect", relicRowName);
    }

    /// <summary>Called when an enemy dies; advances a matching Defeat objective.</summary>
    public void NotifyEnemyDefeated(string enemyRowName)
    {
        NotifyObjective("Defeat", enemyRowName);
    }

    private void NotifyObjective(string objectiveType, string targetName)
    {
        EnsureInitialized();
        var quest = _activeQuest;
        if (quest == null || _isComplete || !_isActive)
            return;

        string questType = quest.ObjectiveType?.Trim() ?? string.Empty;
        if (!string.Equals(questType, objectiveType, StringComparison.OrdinalIgnoreCase))
            return;

        string questTarget = quest.TargetName?.Trim() ?? string.Empty;
        string incomingTarget = targetName?.Trim() ?? string.Empty;
        if (!string.Equals(questTarget, incomingTarget, StringComparison.OrdinalIgnoreCase))
            return;

        int required = Math.Max(1, quest.RequiredCount);
        _progress = Math.Min(required, _progress + 1);

        if (_progress >= required)
            Complete();
        else
        {
            PersistToRunState();
            UpdateQuestLabel();
        }
    }

    public void Complete()
    {
        var quest = _activeQuest;
        if (quest == null)
            return;

        _isComplete = true;
        _isActive = false;

        if (!_rewardGranted)
        {
            _rewardGranted = true;
            string rewardName = GrantReward(quest);
            if (string.IsNullOrWhiteSpace(rewardName))
                rewardName = quest.RewardRow;

            var scene = gameObject?.ContextScene;
            var hero = RpgRuntimeUtil.FindHero(scene);
            string message = $"Quest complete! Received {rewardName}.";
            if (hero != null)
                hero.ShowMessage(message);
            else
                RpgRuntimeUtil.FindComponent<HudController>(scene)?.ShowMessage(message);

            RpgRuntimeUtil.PlayNamedSfx(scene, CompleteSfx ?? hero?.SfxQuest, "SfxQuest");
        }

        PersistToRunState();
        UpdateQuestLabel();
    }

    private string GrantReward(QuestDataComponent quest)
    {
        var scene = gameObject?.ContextScene;
        var reward = RpgRuntimeUtil.FindRow(scene, quest.RewardDatabase, quest.RewardRow);
        if (reward == null)
            return quest.RewardRow ?? string.Empty;

        var hero = RpgRuntimeUtil.FindHero(scene);
        switch (reward)
        {
            case SwordDataComponent sword:
                hero?.EquipSword(sword.DisplayName);
                RpgRuntimeUtil.AddUnique(RpgRunState.OwnedSwords, sword.DisplayName);
                break;
            case ArmorDataComponent armor:
                hero?.EquipArmor(armor.DisplayName);
                RpgRuntimeUtil.AddUnique(RpgRunState.OwnedArmor, armor.DisplayName);
                break;
            case SpellDataComponent spell:
                hero?.EquipSpell(spell.DisplayName);
                RpgRuntimeUtil.AddUnique(RpgRunState.OwnedSpells, spell.DisplayName);
                break;
            case RelicDataComponent relic:
                RpgRuntimeUtil.AddUnique(RpgRunState.OwnedRelics, relic.DisplayName);
                break;
        }

        return reward.DisplayName;
    }

    private QuestDataComponent? ResolveQuestRow(string rowName)
    {
        var scene = gameObject?.ContextScene;
        return RpgRuntimeUtil.FindRow(scene, QuestDatabaseName, rowName) as QuestDataComponent;
    }

    private void PersistToRunState()
    {
        RpgRunState.ActiveQuestRow = !string.IsNullOrWhiteSpace(_activeQuest?.DisplayName)
            ? _activeQuest!.DisplayName
            : RpgRunState.ActiveQuestRow;
        RpgRunState.QuestProgress = _progress;
        RpgRunState.QuestCompleted = _isComplete;
        RpgRunState.QuestRewardClaimed = _rewardGranted;
    }

    public override void Update()
    {
        EnsureInitialized();
        PersistToRunState();
        UpdateQuestLabel();
    }

    private void UpdateQuestLabel()
    {
        string text;
        if (_activeQuest == null)
        {
            text = "No active quest";
        }
        else if (_isComplete)
        {
            text = $"Quest complete: {_activeQuest.Title}";
        }
        else
        {
            int required = Math.Max(1, _activeQuest.RequiredCount);
            text = $"Quest: {_activeQuest.Title} ({_progress}/{required})";
        }

        var scene = gameObject?.ContextScene;
        var hud = RpgRuntimeUtil.FindEntity(scene, "Game")?.GetComponent<HudController>()
                  ?? gameObject?.GetComponent<HudController>()
                  ?? RpgRuntimeUtil.FindComponent<HudController>(scene);
        hud?.SetQuestText(text);
    }
}
