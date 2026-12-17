#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

/// <summary>Outcome of one enemy turn for presentation.</summary>
public sealed class EnemyTurnResult
{
    public string Token { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public int DamageToPlayer { get; set; }
    public int DamageBlocked { get; set; }
    public int BlockGained { get; set; }
    public int Healed { get; set; }
    public int PoisonDamage { get; set; }
    public int EnragedBonus { get; set; }
    public bool EnragedNow { get; set; }
    public bool DeadFromPoison { get; set; }
}

/// <summary>
/// Plain runtime model for one card battle: player resources, enemy state,
/// draw/discard/hand piles and the enemy intent cycle. Kept UI-free so
/// <see cref="CardEffectSystem"/>, the scene controller and tests share it.
/// </summary>
public sealed class CardBattleState
{
    public const int HandLimit = 8;
    public const int DrawPerTurn = 5;
    public const int BaseMaxEnergy = 3;
    public const int BossEnrageBonus = 3;
    public const int DrainHeal = 5;

    public int PlayerHp { get; set; } = 50;
    public int PlayerMaxHp { get; set; } = 50;
    public int PlayerBlock { get; set; }
    public int Energy { get; set; }
    public int MaxEnergy { get; set; } = BaseMaxEnergy;
    public int Strength { get; set; }
    public int Metallicize { get; set; }

    public int EnemyHp { get; set; }
    public int EnemyMaxHp { get; set; }
    public int EnemyBlock { get; set; }
    public int EnemyPoison { get; set; }
    public string EnemyRowKey { get; set; } = string.Empty;
    public string EnemyTitle { get; set; } = string.Empty;
    public bool EnemyIsBoss { get; set; }
    public bool EnemyIsElite { get; set; }
    public bool EnemyEnraged { get; set; }
    public int EnemyPatternIndex { get; set; }

    public int TurnNumber { get; set; }
    public int RelicEnergyBonus { get; set; }

    public List<string> Deck { get; set; } = new();
    public List<string> DrawPile { get; } = new();
    public List<string> Hand { get; } = new();
    public List<string> DiscardPile { get; } = new();

    public bool EnemyDead => EnemyHp <= 0;
    public bool PlayerDead => PlayerHp <= 0;

    public void BeginPlayerTurn(bool firstTurn)
    {
        TurnNumber = firstTurn ? 1 : TurnNumber + 1;
        PlayerBlock = 0;
        Energy = MaxEnergy + ((firstTurn && RelicEnergyBonus > 0) ? RelicEnergyBonus : 0);
        DrawCards(DrawPerTurn);
    }

    public void EndPlayerTurn()
    {
        DiscardPile.AddRange(Hand);
        Hand.Clear();
        if (Metallicize > 0)
            PlayerBlock += Metallicize;
    }

    public int DrawCards(int count, int handLimit = HandLimit)
    {
        var drawn = 0;
        for (var i = 0; i < count; i++)
        {
            if (Hand.Count >= handLimit)
                break;

            if (DrawPile.Count == 0)
            {
                if (DiscardPile.Count == 0)
                    break;

                // Deterministic reshuffle: flip the discard pile back into draw order.
                DrawPile.AddRange(DiscardPile);
                DiscardPile.Clear();
                DrawPile.Reverse();
            }

            if (DrawPile.Count == 0)
                break;

            var top = DrawPile[DrawPile.Count - 1];
            DrawPile.RemoveAt(DrawPile.Count - 1);
            Hand.Add(top);
            drawn++;
        }

        return drawn;
    }

    public bool PlayCardFromHand(string rowKey)
    {
        var index = Hand.FindIndex(card => string.Equals(card, rowKey, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
            return false;

        Hand.RemoveAt(index);
        return true;
    }

    public static string[] ParsePattern(EnemyDataComponent? enemy)
    {
        if (enemy == null || string.IsNullOrWhiteSpace(enemy.Pattern))
            return new[] { "attack" };

        var tokens = enemy.Pattern
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(token => token.ToLowerInvariant())
            .ToArray();
        return tokens.Length == 0 ? new[] { "attack" } : tokens;
    }

    public string CurrentIntentToken(EnemyDataComponent? enemy)
    {
        var tokens = ParsePattern(enemy);
        return tokens[((EnemyPatternIndex % tokens.Length) + tokens.Length) % tokens.Length];
    }

    public int IntentDamage(EnemyDataComponent? enemy)
    {
        if (enemy == null)
            return 0;

        var bonus = EnemyEnraged ? BossEnrageBonus : 0;
        return CurrentIntentToken(enemy) switch
        {
            "heavy" => enemy.HeavyDamage + bonus,
            "attack" => enemy.AttackDamage + bonus,
            "block" => Math.Max(1, enemy.AttackDamage / 2) + bonus,
            "drain" => enemy.AttackDamage + bonus,
            _ => enemy.AttackDamage + bonus,
        };
    }

    public string DescribeIntent(EnemyDataComponent? enemy)
    {
        if (enemy == null)
            return "Intent: -";

        var bonus = EnemyEnraged ? BossEnrageBonus : 0;
        var token = CurrentIntentToken(enemy);
        return token switch
        {
            "heavy" => $"Intent: Heavy Strike {enemy.HeavyDamage + bonus}",
            "block" => $"Intent: Ward {enemy.BlockGain} + Hit {Math.Max(1, enemy.AttackDamage / 2) + bonus}",
            "drain" => $"Intent: Soul Drain {enemy.AttackDamage + bonus} (heals {DrainHeal})",
            _ => $"Intent: Attack {enemy.AttackDamage + bonus}",
        };
    }

    /// <summary>Returns true when this call flipped a boss into its enraged phase.</summary>
    public bool CheckEnrage(EnemyDataComponent? enemy)
    {
        if (enemy == null || !enemy.IsBoss || EnemyEnraged || EnemyHp <= 0)
            return false;

        var threshold = Math.Max(1, (int)Math.Floor(EnemyMaxHp * Math.Clamp(enemy.EnrageAt, 0.1f, 0.9f)));
        if (EnemyHp > threshold)
            return false;

        EnemyEnraged = true;
        return true;
    }

    public EnemyTurnResult ResolveEnemyTurn(EnemyDataComponent? enemy)
    {
        var result = new EnemyTurnResult();
        EnemyBlock = 0;

        if (EnemyPoison > 0 && EnemyHp > 0)
        {
            var poisonDamage = Math.Min(EnemyHp, EnemyPoison);
            EnemyHp -= poisonDamage;
            EnemyPoison = Math.Max(0, EnemyPoison - 1);
            result.PoisonDamage = poisonDamage;
            if (CheckEnrage(enemy))
                result.EnragedNow = true;

            if (EnemyHp <= 0)
            {
                result.DeadFromPoison = true;
                result.Summary = $"Poison deals {poisonDamage} - {EnemyTitle} dissolves!";
                return result;
            }
        }

        if (enemy == null || EnemyHp <= 0)
        {
            result.Summary = $"{EnemyTitle} is defeated.";
            return result;
        }

        var bonus = EnemyEnraged ? BossEnrageBonus : 0;
        var token = CurrentIntentToken(enemy);
        result.Token = token;
        EnemyPatternIndex++;

        switch (token)
        {
            case "heavy":
            {
                var damage = enemy.HeavyDamage + bonus;
                result.EnragedBonus = bonus;
                ApplyDamageToPlayer(damage, result);
                result.Summary = $"{EnemyTitle} lands a Heavy Strike for {result.DamageToPlayer} damage" +
                    (result.DamageBlocked > 0 ? $" ({result.DamageBlocked} blocked)." : ".");
                break;
            }
            case "block":
            {
                result.BlockGained = enemy.BlockGain;
                EnemyBlock += enemy.BlockGain;
                var damage = Math.Max(1, enemy.AttackDamage / 2) + bonus;
                ApplyDamageToPlayer(damage, result);
                result.Summary = $"{EnemyTitle} raises a ward (+{enemy.BlockGain} Block) and strikes for {result.DamageToPlayer}.";
                break;
            }
            case "drain":
            {
                var damage = enemy.AttackDamage + bonus;
                ApplyDamageToPlayer(damage, result);
                var before = EnemyHp;
                EnemyHp = Math.Min(EnemyMaxHp, EnemyHp + DrainHeal);
                result.Healed = EnemyHp - before;
                result.Summary = $"{EnemyTitle} uses Soul Drain for {result.DamageToPlayer} damage and heals {result.Healed}.";
                break;
            }
            default:
            {
                var damage = enemy.AttackDamage + bonus;
                result.EnragedBonus = bonus;
                ApplyDamageToPlayer(damage, result);
                result.Summary = $"{EnemyTitle} attacks for {result.DamageToPlayer} damage" +
                    (result.DamageBlocked > 0 ? $" ({result.DamageBlocked} blocked)." : ".");
                break;
            }
        }

        if (result.PoisonDamage > 0)
            result.Summary = $"Poison deals {result.PoisonDamage}. " + result.Summary;

        if (CheckEnrage(enemy))
            result.EnragedNow = true;

        return result;
    }

    private void ApplyDamageToPlayer(int amount, EnemyTurnResult result)
    {
        var blocked = Math.Min(PlayerBlock, amount);
        PlayerBlock -= blocked;
        var remaining = Math.Max(0, amount - blocked);
        PlayerHp = Math.Max(0, PlayerHp - remaining);
        result.DamageBlocked += blocked;
        result.DamageToPlayer += remaining;
    }
}
