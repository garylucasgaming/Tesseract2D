#nullable enable
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework;

/// <summary>
/// World pickup driven by any item row (Sword/Armor/Spell/Relic) bound through
/// its sibling <see cref="DataRowSlotComponent"/>. Applies the row's icon
/// slice/tint to its sprite and, on <see cref="Collect"/> (wired from
/// InteractionComponent.OnInteract), records ownership, equips gear or
/// notifies the quest tracker for relics, then destroys itself.
/// </summary>
public class PickupActor : ScriptComponent
{
    public bool Collected => _collected;
    public DataComponent? Row => _row;

    private const string PickupSheetPath = "dungeon_tiles";

    private DataComponent? _row;
    private bool _collected;
    private bool _initialized;

    public override void Start()
    {
        if (!IsActive)
            IsActive = true;
        _initialized = true;
        InitializeFromRow();
    }

    private void EnsureInitialized()
    {
        if (_initialized)
            return;

        _initialized = true;
        InitializeFromRow();
    }

    private void InitializeFromRow()
    {
        if (gameObject == null)
            return;

        var slot = gameObject.GetComponent<DataRowSlotComponent>();
        _row = slot?.Resolve() ?? slot?.GetRow<DataComponent>();
        if (_row == null)
            return;

        int slice;
        float r, g, b;
        string sheet = PickupSheetPath;
        switch (_row)
        {
            case SwordDataComponent sword:
                slice = sword.IconSlice;
                r = sword.TintR; g = sword.TintG; b = sword.TintB;
                sheet = sword.IconSheet;
                break;
            case ArmorDataComponent armor:
                slice = armor.IconSlice;
                r = armor.TintR; g = armor.TintG; b = armor.TintB;
                sheet = armor.IconSheet;
                break;
            case SpellDataComponent spell:
                slice = spell.IconSlice;
                r = spell.TintR; g = spell.TintG; b = spell.TintB;
                sheet = spell.IconSheet;
                break;
            case RelicDataComponent relic:
                slice = relic.IconSlice;
                r = relic.TintR; g = relic.TintG; b = relic.TintB;
                sheet = relic.IconSheet;
                break;
            default:
                return;
        }

        var sprite = gameObject.GetComponent<SpriteComponent>();
        if (sprite == null)
            sprite = gameObject.AddComponent<SpriteComponent>();
        sprite.SpriteSheetPath = string.IsNullOrWhiteSpace(sheet) ? PickupSheetPath : sheet;
        sprite.SliceIndex = slice;
        sprite.Colour = RpgRuntimeUtil.ToSpriteColour(r, g, b);
    }

    /// <summary>InteractionComponent.OnInteract target: collects the bound row once and despawns.</summary>
    public void Collect()
    {
        if (_collected)
            return;

        EnsureInitialized();
        _collected = true;

        var row = _row ?? gameObject?.GetComponent<DataRowSlotComponent>()?.Resolve();
        _row = row;

        var scene = gameObject?.ContextScene;
        var hero = RpgRuntimeUtil.FindHero(scene);

        switch (row)
        {
            case SwordDataComponent sword:
                RpgRuntimeUtil.AddUnique(RpgRunState.OwnedSwords, sword.DisplayName);
                hero?.EquipSword(sword.DisplayName);
                hero?.ShowMessage($"Found {sword.DisplayName}!");
                RpgRuntimeUtil.PlayNamedSfx(scene, hero?.SfxPickup, "SfxPickup");
                break;

            case ArmorDataComponent armor:
                RpgRuntimeUtil.AddUnique(RpgRunState.OwnedArmor, armor.DisplayName);
                hero?.EquipArmor(armor.DisplayName);
                hero?.ShowMessage($"Found {armor.DisplayName}!");
                RpgRuntimeUtil.PlayNamedSfx(scene, hero?.SfxPickup, "SfxPickup");
                break;

            case SpellDataComponent spell:
                RpgRuntimeUtil.AddUnique(RpgRunState.OwnedSpells, spell.DisplayName);
                hero?.EquipSpell(spell.DisplayName);
                hero?.ShowMessage($"Found {spell.DisplayName}!");
                RpgRuntimeUtil.PlayNamedSfx(scene, hero?.SfxPickup, "SfxPickup");
                break;

            case RelicDataComponent relic:
                RpgRuntimeUtil.AddUnique(RpgRunState.OwnedRelics, relic.DisplayName);
                hero?.ShowMessage($"Found {relic.DisplayName}!");
                var tracker = RpgRuntimeUtil.FindEntity(scene, "Game")?.GetComponent<QuestTracker>()
                              ?? RpgRuntimeUtil.FindComponent<QuestTracker>(scene);
                tracker?.NotifyCollected(relic.DisplayName);
                RpgRuntimeUtil.PlayNamedSfx(scene, hero?.SfxPickup, "SfxPickup");
                break;
        }

        gameObject?.Destroy();
    }
}
