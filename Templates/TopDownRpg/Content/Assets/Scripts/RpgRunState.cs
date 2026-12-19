#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.Runtime;
using Engine.Core.Utilities;

/// <summary>
/// Template-local cross-scene run state for the RPG slice. Values live on the
/// session's <see cref="SessionGlobals.GlobalState"/> store (BF34): the host
/// wires the store before the first scene activates, so state survives
/// <c>RequestSceneChange</c> reloads (town ↔ dungeon) within one session but
/// never leaks across hosts. These are runtime values, not serialized save
/// data; <see cref="Reset"/> returns a fresh run and a new host starts empty.
/// Reach the per-scene view through <see cref="For"/>. A session without a
/// wired store reads defaults and drops writes (editor previews), loudly once.
/// </summary>
public sealed class RpgRunState
{
    private const string KeyPrefix = "rpg.run.";
    private const string KeyInitialized = KeyPrefix + "initialized";
    private const string KeySwordRow = KeyPrefix + "swordRow";
    private const string KeyArmorRow = KeyPrefix + "armorRow";
    private const string KeySpellRow = KeyPrefix + "spellRow";
    private const string KeyHealth = KeyPrefix + "health";
    private const string KeyMaxHealth = KeyPrefix + "maxHealth";
    private const string KeyMana = KeyPrefix + "mana";
    private const string KeyMaxMana = KeyPrefix + "maxMana";
    private const string KeyGold = KeyPrefix + "gold";
    private const string KeyActiveQuestRow = KeyPrefix + "activeQuestRow";
    private const string KeyQuestProgress = KeyPrefix + "questProgress";
    private const string KeyQuestCompleted = KeyPrefix + "questCompleted";
    private const string KeyQuestRewardClaimed = KeyPrefix + "questRewardClaimed";
    private const string KeyOwnedSwords = KeyPrefix + "ownedSwords";
    private const string KeyOwnedArmor = KeyPrefix + "ownedArmor";
    private const string KeyOwnedSpells = KeyPrefix + "ownedSpells";
    private const string KeyOwnedRelics = KeyPrefix + "ownedRelics";
    private const string KeyKills = KeyPrefix + "kills";

    private const string ListSeparator = "\n";

    private static bool _warnedNoStore;

    private readonly GlobalStateStore? _store;

    private RpgRunState(GlobalStateStore? store) => _store = store;

    /// <summary>The run-state view bound to a scene's session.</summary>
    public static RpgRunState For(GameScene? scene) => new(scene?.Session?.GlobalState);

    /// <summary>Clears every run-state key on the scene's session (a fresh run).</summary>
    public static void Reset(GameScene? scene) => For(scene).Clear();

    public bool Initialized
    {
        get => GetBool(KeyInitialized);
        set => Set(KeyInitialized, value);
    }

    public string SwordRow
    {
        get => GetString(KeySwordRow);
        set => Set(KeySwordRow, value);
    }

    public string ArmorRow
    {
        get => GetString(KeyArmorRow);
        set => Set(KeyArmorRow, value);
    }

    public string SpellRow
    {
        get => GetString(KeySpellRow);
        set => Set(KeySpellRow, value);
    }

    public int Health
    {
        get => GetInt(KeyHealth);
        set => Set(KeyHealth, value);
    }

    public int MaxHealth
    {
        get => GetInt(KeyMaxHealth);
        set => Set(KeyMaxHealth, value);
    }

    public int Mana
    {
        get => GetInt(KeyMana);
        set => Set(KeyMana, value);
    }

    public int MaxMana
    {
        get => GetInt(KeyMaxMana);
        set => Set(KeyMaxMana, value);
    }

    public int Gold
    {
        get => GetInt(KeyGold);
        set => Set(KeyGold, value);
    }

    public string ActiveQuestRow
    {
        get => GetString(KeyActiveQuestRow);
        set => Set(KeyActiveQuestRow, value);
    }

    public int QuestProgress
    {
        get => GetInt(KeyQuestProgress);
        set => Set(KeyQuestProgress, value);
    }

    public bool QuestCompleted
    {
        get => GetBool(KeyQuestCompleted);
        set => Set(KeyQuestCompleted, value);
    }

    public bool QuestRewardClaimed
    {
        get => GetBool(KeyQuestRewardClaimed);
        set => Set(KeyQuestRewardClaimed, value);
    }

    public List<string> OwnedSwords
    {
        get => GetList(KeyOwnedSwords);
        set => SetList(KeyOwnedSwords, value);
    }

    public List<string> OwnedArmor
    {
        get => GetList(KeyOwnedArmor);
        set => SetList(KeyOwnedArmor, value);
    }

    public List<string> OwnedSpells
    {
        get => GetList(KeyOwnedSpells);
        set => SetList(KeyOwnedSpells, value);
    }

    public List<string> OwnedRelics
    {
        get => GetList(KeyOwnedRelics);
        set => SetList(KeyOwnedRelics, value);
    }

    public int Kills
    {
        get => GetInt(KeyKills);
        set => Set(KeyKills, value);
    }

    /// <summary>Adds a sword row name to the owned list (deduplicated, OrdinalIgnoreCase).</summary>
    public void AddOwnedSword(string rowName) => AddToList(KeyOwnedSwords, rowName);

    /// <summary>Adds an armor row name to the owned list (deduplicated, OrdinalIgnoreCase).</summary>
    public void AddOwnedArmor(string rowName) => AddToList(KeyOwnedArmor, rowName);

    /// <summary>Adds a spell row name to the owned list (deduplicated, OrdinalIgnoreCase).</summary>
    public void AddOwnedSpell(string rowName) => AddToList(KeyOwnedSpells, rowName);

    /// <summary>Adds a relic row name to the owned list (deduplicated, OrdinalIgnoreCase).</summary>
    public void AddOwnedRelic(string rowName) => AddToList(KeyOwnedRelics, rowName);

    private void Clear()
    {
        if (_store == null)
            return;

        _store.Remove(KeyInitialized);
        _store.Remove(KeySwordRow);
        _store.Remove(KeyArmorRow);
        _store.Remove(KeySpellRow);
        _store.Remove(KeyHealth);
        _store.Remove(KeyMaxHealth);
        _store.Remove(KeyMana);
        _store.Remove(KeyMaxMana);
        _store.Remove(KeyGold);
        _store.Remove(KeyActiveQuestRow);
        _store.Remove(KeyQuestProgress);
        _store.Remove(KeyQuestCompleted);
        _store.Remove(KeyQuestRewardClaimed);
        _store.Remove(KeyOwnedSwords);
        _store.Remove(KeyOwnedArmor);
        _store.Remove(KeyOwnedSpells);
        _store.Remove(KeyOwnedRelics);
        _store.Remove(KeyKills);
    }

    private bool GetBool(string key)
        => _store != null && _store.TryGet(key, out bool value) && value;

    private int GetInt(string key)
        => _store != null && _store.TryGet(key, out int value) ? value : 0;

    private string GetString(string key)
        => _store != null && _store.TryGet(key, out string value) ? value : string.Empty;

    private List<string> GetList(string key)
    {
        if (_store == null || !_store.TryGet(key, out string joined) || string.IsNullOrEmpty(joined))
            return new List<string>();
        return new List<string>(joined.Split(ListSeparator));
    }

    private void Set<T>(string key, T value)
    {
        if (_store == null)
        {
            WarnNoStore();
            return;
        }

        _store.Set(key, value);
    }

    private void SetList(string key, List<string>? items)
    {
        var list = items ?? new List<string>();
        if (list.Count == 0)
        {
            if (_store != null)
                _store.Remove(key);
            else
                WarnNoStore();
            return;
        }

        Set(key, string.Join(ListSeparator, list));
    }

    private void AddToList(string key, string? rowName)
    {
        if (string.IsNullOrWhiteSpace(rowName))
            return;

        var list = GetList(key);
        foreach (var existing in list)
        {
            if (string.Equals(existing, rowName, StringComparison.OrdinalIgnoreCase))
                return;
        }

        list.Add(rowName!);
        SetList(key, list);
    }

    private static void WarnNoStore()
    {
        if (_warnedNoStore)
            return;

        _warnedNoStore = true;
        Log.Warning("[RpgRunState] Session has no GlobalState wired; run state is not persisted " +
                    "(editor preview). Hosts must point SessionGlobals.GlobalState at GameRuntime.GlobalState.");
    }
}
