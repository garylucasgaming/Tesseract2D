#nullable enable
using System.Collections.Generic;
using System;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Systems;
using Engine.Core.Runtime;

/// <summary>
/// Queue component on the Game entity polled by <see cref="CardEffectSystem"/>.
/// Controllers enqueue one request per played card; the system resolves the
/// database row's effect parameters and hands the result back.
/// </summary>
public class CardEffectQueueComponent : GameComponent
{
    public List<CardPlayRequest> Pending { get; } = new();
}

public sealed class CardPlayRequest
{
    public string CardRow { get; set; } = string.Empty;
}

public sealed class CardEffectResult
{
    public string CardRow { get; set; } = string.Empty;
    public string CardTitle { get; set; } = string.Empty;
    public int TotalDamage { get; set; }
    public int DamageBlockedByEnemy { get; set; }
    public int BlockGained { get; set; }
    public int CardsDrawn { get; set; }
    public int EnergyGained { get; set; }
    public int Healed { get; set; }
    public int PoisonApplied { get; set; }
    public int StrengthGained { get; set; }
    public int MetallicizeGained { get; set; }

    public bool DealtDamage => TotalDamage > 0;
    public bool DidAnything =>
        TotalDamage > 0 || DamageBlockedByEnemy > 0 || BlockGained > 0 || CardsDrawn > 0 ||
        EnergyGained > 0 || Healed > 0 || PoisonApplied > 0 || StrengthGained > 0 || MetallicizeGained > 0;
}

/// <summary>
/// Template-local rules system (registered in the scene's Systems list): drains
/// <see cref="CardEffectQueueComponent"/> requests on the Game entity and applies
/// the resolved card row's effect parameters to the active
/// <see cref="CardBattleState"/>. Every card effect comes from database columns.
/// </summary>
public class CardEffectSystem : GameSystem
{
    public override IComponentQuery RequiredComponents { get; set; }

    public CardEffectSystem()
    {
        RequiredComponents = Query.Has<CardEffectQueueComponent>();
        UsedInEditor = false;
        UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
    }

    public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
    {
        if (!(ContextScene?.Context.PlayState ?? false))
            return;

        List<CardRogueliteGame>? controllers = null;
        foreach (var entity in gameObjects)
        {
            var queue = entity.GetComponent<CardEffectQueueComponent>();
            var controller = entity.GetComponent<CardRogueliteGame>();
            if (controller != null)
            {
                controllers ??= new List<CardRogueliteGame>();
                controllers.Add(controller);
            }

            if (queue == null || !queue.isEnabled || queue.Pending.Count == 0)
                continue;

            if (controller == null || controller.Battle == null)
            {
                queue.Pending.Clear();
                continue;
            }

            while (queue.Pending.Count > 0)
            {
                var request = queue.Pending[0];
                queue.Pending.RemoveAt(0);

                var card = FindCardRow(entity.ContextScene, request.CardRow);
                if (card == null || controller.Battle == null)
                    continue;

                var result = ResolveCard(card, controller.Battle);
                controller.OnCardEffectResolved(card, result);
            }
        }

        if (controllers != null)
        {
            for (var i = 0; i < controllers.Count; i++)
                controllers[i].FlushDeferredCardViews();
        }
    }

    /// <summary>Resolves a card row by its database key (DisplayName) from the Cards database.</summary>
    public static CardDataComponent? FindCardRow(GameScene? scene, string? rowKey)
    {
        if (scene?.Database == null || string.IsNullOrWhiteSpace(rowKey))
            return null;

        var database = scene.Database.GetDatabaseByName("Cards");
        return database?.GetComponent(rowKey!) as CardDataComponent;
    }

    /// <summary>
    /// Applies one card row's effect parameters to the battle state and returns a
    /// summary for presentation. Pure rules math - no UI or scene access - so it
    /// can be unit-tested directly and stays deterministic.
    /// </summary>
    public static CardEffectResult ResolveCard(CardDataComponent card, CardBattleState state)
    {
        var result = new CardEffectResult { CardRow = card.DisplayName, CardTitle = card.Title };

        if (card.Damage > 0)
        {
            var hits = Math.Max(1, card.Hits);
            var perHit = Math.Max(0, card.Damage + state.Strength);
            for (var i = 0; i < hits; i++)
            {
                if (state.EnemyHp <= 0)
                    break;

                var incoming = perHit;
                var blocked = Math.Min(state.EnemyBlock, incoming);
                state.EnemyBlock -= blocked;
                incoming -= blocked;
                result.DamageBlockedByEnemy += blocked;

                if (incoming > 0)
                {
                    state.EnemyHp = Math.Max(0, state.EnemyHp - incoming);
                    result.TotalDamage += incoming;
                }
            }
        }

        if (card.Block > 0)
        {
            state.PlayerBlock += card.Block;
            result.BlockGained += card.Block;
        }

        if (card.Heal > 0)
        {
            var before = state.PlayerHp;
            state.PlayerHp = Math.Min(state.PlayerMaxHp, state.PlayerHp + card.Heal);
            result.Healed += state.PlayerHp - before;
        }

        if (card.EnergyGain > 0)
        {
            state.Energy += card.EnergyGain;
            result.EnergyGained += card.EnergyGain;
        }

        if (card.Poison > 0)
        {
            state.EnemyPoison += card.Poison;
            result.PoisonApplied += card.Poison;
        }

        if (card.Strength > 0)
        {
            state.Strength += card.Strength;
            result.StrengthGained += card.Strength;
        }

        if (card.Metallicize > 0)
        {
            state.Metallicize += card.Metallicize;
            result.MetallicizeGained += card.Metallicize;
        }

        if (card.Draw > 0)
            result.CardsDrawn = state.DrawCards(card.Draw);

        return result;
    }
}
