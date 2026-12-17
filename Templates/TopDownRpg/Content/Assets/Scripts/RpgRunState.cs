#nullable enable
using System.Collections.Generic;

/// <summary>
/// Template-local session state that survives <c>RequestSceneChange</c>
/// reloads (town ↔ dungeon). These are plain static fields, not serialized
/// save data; <see cref="Reset"/> returns a fresh run.
/// </summary>
public static class RpgRunState
{
    public static bool Initialized { get; set; }

    public static string SwordRow { get; set; } = string.Empty;
    public static string ArmorRow { get; set; } = string.Empty;
    public static string SpellRow { get; set; } = string.Empty;

    public static int Health { get; set; }
    public static int MaxHealth { get; set; }
    public static int Mana { get; set; }
    public static int MaxMana { get; set; }
    public static int Gold { get; set; }

    public static string ActiveQuestRow { get; set; } = string.Empty;
    public static int QuestProgress { get; set; }
    public static bool QuestCompleted { get; set; }
    public static bool QuestRewardClaimed { get; set; }

    public static List<string> OwnedSwords { get; set; } = new();
    public static List<string> OwnedArmor { get; set; } = new();
    public static List<string> OwnedSpells { get; set; } = new();
    public static List<string> OwnedRelics { get; set; } = new();

    public static int Kills { get; set; }

    public static void Reset()
    {
        Initialized = false;
        SwordRow = string.Empty;
        ArmorRow = string.Empty;
        SpellRow = string.Empty;
        Health = 0;
        MaxHealth = 0;
        Mana = 0;
        MaxMana = 0;
        Gold = 0;
        ActiveQuestRow = string.Empty;
        QuestProgress = 0;
        QuestCompleted = false;
        QuestRewardClaimed = false;
        OwnedSwords.Clear();
        OwnedArmor.Clear();
        OwnedSpells.Clear();
        OwnedRelics.Clear();
        Kills = 0;
    }
}
