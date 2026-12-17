#nullable enable
using System;

/// <summary>Run-wide constants and the monotonic run serial used for seeding.</summary>
public static class CardRogueliteRun
{
    public const int StartMaxHp = 50;
    public const string CardDatabaseName = "Cards";
    public const string EnemyDatabaseName = "Enemies";
    public const string RelicDatabaseName = "Relics";

    public static readonly string[] StarterDeck =
    {
        "Strike", "Strike", "Strike", "Strike",
        "Guard", "Guard", "Guard",
        "Spark",
    };

    /// <summary>Incremented per new run; feeds the NoiseComponent-derived seed.</summary>
    public static int RunSerial { get; private set; }

    public static int NextRunNumber() => ++RunSerial;

    public static void ResetSerial() => RunSerial = 0;
}
