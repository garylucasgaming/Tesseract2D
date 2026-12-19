#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;

/// <summary>
/// Player controller/presenter for the top-down RPG template. Reads the
/// three typed <see cref="DataLinkComponent"/> subclasses (sword/armor/spell)
/// to derive movement speed, max health, attack/cast behaviour and HUD
/// equipment icons; mirrors health/mana/loadout into <see cref="RpgRunState"/>
/// so a scene change preserves progress.
/// </summary>
public class HeroController : ScriptComponent
{
    // Serialized tuning and optional SFX entity references.
    public float BaseMoveSpeed = 110f;
    public int BaseMaxHealth = 100;
    public int BaseMaxMana = 50;
    public float ManaRegenPerSecond = 3f;
    public float InvulnerabilityDuration = 0.8f;
    public float EnemyHitRadius = 16f;
    public string SpellSheetPath = "dungeon_tiles";
    public GameObject? SfxSword;
    public GameObject? SfxHit;
    public GameObject? SfxSpell;
    public GameObject? SfxPickup;
    public GameObject? SfxQuest;

    public SwordDataComponent? Sword => _swordSlot?.GetRow<SwordDataComponent>() ?? _sword;
    public ArmorDataComponent? Armor => _armorSlot?.GetRow<ArmorDataComponent>() ?? _armor;
    public SpellDataComponent? Spell => _spellSlot?.GetRow<SpellDataComponent>() ?? _spell;
    public int Health => _health;
    public int MaxHealth => _maxHealth;
    public int Mana => _mana;
    public int MaxMana => _maxMana;
    public string Facing => _facing;
    public bool IsInvulnerable => _invulnerabilityTimer > 0f;
    public float AttackCooldownRemaining => _attackCooldownRemaining;
    public float SpellCooldownRemaining => _spellCooldownRemaining;
    public bool IsDialogueOpen => RpgRuntimeUtil.IsDialogueOpen(gameObject?.ContextScene);

    private float FrameDt => DeltaTime;
    private const string IconSheetPath = "dungeon_tiles";
    private const string SpellPrefabName = "SpellProjectile";

    private TransformComponent? _transform;
    private PlayerControllerComponent? _controller;
    private StateComponent? _stateComponent;
    private SwordSlotComponent? _swordSlot;
    private ArmorSlotComponent? _armorSlot;
    private SpellSlotComponent? _spellSlot;
    private HudController? _hud;

    private SwordDataComponent? _sword;
    private ArmorDataComponent? _armor;
    private SpellDataComponent? _spell;

    private Vector2 _spawnPosition;
    private bool _spawnCaptured;
    private int _health;
    private int _maxHealth = 100;
    private int _mana;
    private int _maxMana = 50;
    private string _facing = "down";
    private float _attackCooldownRemaining;
    private float _spellCooldownRemaining;
    private float _invulnerabilityTimer;
    private float _manaRegenAccumulator;
    private int _observedSwordVersion = -1;
    private int _observedArmorVersion = -1;
    private int _observedSpellVersion = -1;
    private readonly Random _critRng = new Random(1337);

    private void EnsureReferences()
    {
        if (gameObject == null)
            return;

        _transform ??= gameObject.GetComponent<TransformComponent>();
        _controller ??= gameObject.GetComponent<PlayerControllerComponent>();
        _stateComponent ??= gameObject.GetComponent<StateComponent>();
        _swordSlot ??= gameObject.GetComponent<SwordSlotComponent>();
        _armorSlot ??= gameObject.GetComponent<ArmorSlotComponent>();
        _spellSlot ??= gameObject.GetComponent<SpellSlotComponent>();
        EnsureHud();
    }

    private void EnsureHud()
    {
        if (_hud != null && _hud.gameObject != null)
            return;

        var scene = gameObject?.ContextScene;
        _hud = RpgRuntimeUtil.FindComponent<HudController>(scene);
    }

    private void ResolveSlots()
    {
        if (gameObject == null)
            return;

        _swordSlot ??= gameObject.GetComponent<SwordSlotComponent>();
        _armorSlot ??= gameObject.GetComponent<ArmorSlotComponent>();
        _spellSlot ??= gameObject.GetComponent<SpellSlotComponent>();
    }

    private void CaptureSpawnIfNeeded()
    {
        if (_spawnCaptured || _transform == null)
            return;

        _spawnPosition = _transform.WorldPosition;
        _spawnCaptured = true;
    }

    public override void Start()
    {
        if (!IsActive)
            IsActive = true;
        EnsureReferences();
        CaptureSpawnIfNeeded();
        ResolveSlots();

        _attackCooldownRemaining = 0f;
        _spellCooldownRemaining = 0f;
        _invulnerabilityTimer = 0f;
        _manaRegenAccumulator = 0f;

        var run = RpgRunState.For(gameObject?.ContextScene);
        bool restored = run.Initialized;
        if (restored)
        {
            ApplySavedRow(_swordSlot, run.SwordRow);
            ApplySavedRow(_armorSlot, run.ArmorRow);
            ApplySavedRow(_spellSlot, run.SpellRow);
            _health = run.Health;
            _mana = run.Mana;
        }
        else
        {
            _swordSlot?.Resolve();
            _armorSlot?.Resolve();
            _spellSlot?.Resolve();
        }

        ApplyLoadout();

        if (!restored)
        {
            _health = _maxHealth;
            _mana = _maxMana;
            run.Initialized = true;
        }

        _health = Math.Clamp(_health, 0, Math.Max(0, _maxHealth));
        _mana = Math.Clamp(_mana, 0, Math.Max(0, _maxMana));
        SaveRunState();
        UpdateHud();
    }

    /// <summary>
    /// Re-derives speed, max health/mana, clamps current pools and updates HUD
    /// equipment from the currently bound slot rows. Never stacks bonuses.
    /// </summary>
    public void ApplyLoadout()
    {
        EnsureReferences();
        ResolveSlots();

        _sword = _swordSlot?.GetRow<SwordDataComponent>();
        _armor = _armorSlot?.GetRow<ArmorDataComponent>();
        _spell = _spellSlot?.GetRow<SpellDataComponent>();

        if (_controller != null)
        {
            float multiplier = _armor?.MoveSpeedMultiplier ?? 1f;
            _controller.Speed = BaseMoveSpeed * multiplier;
        }

        _maxHealth = Math.Max(1, BaseMaxHealth + (_armor?.MaxHealthBonus ?? 0));
        _maxMana = Math.Max(0, BaseMaxMana);

        if (_health > _maxHealth)
            _health = _maxHealth;
        if (_health < 0)
            _health = 0;
        if (_mana > _maxMana)
            _mana = _maxMana;
        if (_mana < 0)
            _mana = 0;

        _observedSwordVersion = _swordSlot?.ChangeVersion ?? -1;
        _observedArmorVersion = _armorSlot?.ChangeVersion ?? -1;
        _observedSpellVersion = _spellSlot?.ChangeVersion ?? -1;

        SaveRunState();
        UpdateHud();
    }

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if (scene?.Context?.PlayState != true)
            return;

        // Doc 35 §8: the shell pause menu freezes the whole simulation, not
        // just the player motor.
        if (RpgRuntimeUtil.IsPaused(scene))
            return;

        EnsureReferences();
        ResolveSlots();

        RefreshIfSlotsChanged();

        if (_attackCooldownRemaining > 0f)
            _attackCooldownRemaining = Math.Max(0f, _attackCooldownRemaining - FrameDt);
        if (_spellCooldownRemaining > 0f)
            _spellCooldownRemaining = Math.Max(0f, _spellCooldownRemaining - FrameDt);
        if (_invulnerabilityTimer > 0f)
            _invulnerabilityTimer = Math.Max(0f, _invulnerabilityTimer - FrameDt);

        if (_mana < _maxMana && ManaRegenPerSecond > 0f)
        {
            _manaRegenAccumulator += ManaRegenPerSecond * FrameDt;
            if (_manaRegenAccumulator >= 1f)
            {
                int whole = (int)Math.Floor(_manaRegenAccumulator);
                _manaRegenAccumulator -= whole;
                _mana = Math.Min(_maxMana, _mana + whole);
            }
        }
        else if (_mana >= _maxMana)
        {
            _manaRegenAccumulator = 0f;
        }

        if (!IsDialogueOpen)
        {
            if (Input.WasPressed("CycleSword"))
                CycleSword();
            if (Input.WasPressed("CycleArmor"))
                CycleArmor();
            if (Input.WasPressed("CycleSpell"))
                CycleSpell();
        }

        Vector2 move = _controller?.MoveInput ?? Vector2.Zero;
        bool hasMove = move.LengthSquared() > 0.0001f;
        if (hasMove)
            UpdateFacing(move);

        if (!IsDialogueOpen && _stateComponent != null)
        {
            string desired = (hasMove ? "walk_" : "idle_") + _facing;
            _stateComponent.SetState(desired);
        }

        SaveRunState();
        UpdateHud();
    }

    /// <summary>Equips a sword row by name; false when missing or not a sword row.</summary>
    public bool EquipSword(string rowName)
    {
        EnsureReferences();
        ResolveSlots();
        if (_swordSlot == null || string.IsNullOrWhiteSpace(rowName))
            return false;

        string previousName = _swordSlot.RowName;
        Guid previousId = _swordSlot.RowId;
        if (!_swordSlot.SelectRow(rowName) || _swordSlot.GetRow<SwordDataComponent>() == null)
        {
            RestoreSlot(_swordSlot, previousName, previousId);
            return false;
        }

        ApplyLoadout();
        RpgRunState.For(gameObject?.ContextScene).Initialized = true;
        SaveRunState();
        return true;
    }

    /// <summary>Equips an armor row by name; false when missing or not an armor row.</summary>
    public bool EquipArmor(string rowName)
    {
        EnsureReferences();
        ResolveSlots();
        if (_armorSlot == null || string.IsNullOrWhiteSpace(rowName))
            return false;

        string previousName = _armorSlot.RowName;
        Guid previousId = _armorSlot.RowId;
        if (!_armorSlot.SelectRow(rowName) || _armorSlot.GetRow<ArmorDataComponent>() == null)
        {
            RestoreSlot(_armorSlot, previousName, previousId);
            return false;
        }

        ApplyLoadout();
        RpgRunState.For(gameObject?.ContextScene).Initialized = true;
        SaveRunState();
        return true;
    }

    /// <summary>Equips a spell row by name; false when missing or not a spell row.</summary>
    public bool EquipSpell(string rowName)
    {
        EnsureReferences();
        ResolveSlots();
        if (_spellSlot == null || string.IsNullOrWhiteSpace(rowName))
            return false;

        string previousName = _spellSlot.RowName;
        Guid previousId = _spellSlot.RowId;
        if (!_spellSlot.SelectRow(rowName) || _spellSlot.GetRow<SpellDataComponent>() == null)
        {
            RestoreSlot(_spellSlot, previousName, previousId);
            return false;
        }

        ApplyLoadout();
        RpgRunState.For(gameObject?.ContextScene).Initialized = true;
        SaveRunState();
        return true;
    }

    /// <summary>Cycles to the next owned sword row (Q / 1).</summary>
    public bool CycleSword()
    {
        EnsureReferences();
        ResolveSlots();
        RefreshIfSlotsChanged();
        string current = _swordSlot?.RowName ?? _sword?.DisplayName ?? string.Empty;
        string? next = NextOwned(RpgRunState.For(gameObject?.ContextScene).OwnedSwords, current);
        if (next == null || string.Equals(next, current, StringComparison.OrdinalIgnoreCase))
        {
            ShowMessage("No other swords owned");
            return false;
        }
        if (!EquipSword(next))
            return false;
        ShowMessage($"Equipped {next}");
        RpgRuntimeUtil.PlayNamedSfx(gameObject?.ContextScene, SfxPickup, "SfxPickup");
        return true;
    }

    /// <summary>Cycles to the next owned armor row (R / 2).</summary>
    public bool CycleArmor()
    {
        EnsureReferences();
        ResolveSlots();
        RefreshIfSlotsChanged();
        string current = _armorSlot?.RowName ?? _armor?.DisplayName ?? string.Empty;
        string? next = NextOwned(RpgRunState.For(gameObject?.ContextScene).OwnedArmor, current);
        if (next == null || string.Equals(next, current, StringComparison.OrdinalIgnoreCase))
        {
            ShowMessage("No other armor owned");
            return false;
        }
        if (!EquipArmor(next))
            return false;
        ShowMessage($"Equipped {next}");
        RpgRuntimeUtil.PlayNamedSfx(gameObject?.ContextScene, SfxPickup, "SfxPickup");
        return true;
    }

    /// <summary>Cycles to the next owned spell row (F / 3).</summary>
    public bool CycleSpell()
    {
        EnsureReferences();
        ResolveSlots();
        RefreshIfSlotsChanged();
        string current = _spellSlot?.RowName ?? _spell?.DisplayName ?? string.Empty;
        string? next = NextOwned(RpgRunState.For(gameObject?.ContextScene).OwnedSpells, current);
        if (next == null || string.Equals(next, current, StringComparison.OrdinalIgnoreCase))
        {
            ShowMessage("No other spells owned");
            return false;
        }
        if (!EquipSpell(next))
            return false;
        ShowMessage($"Equipped {next}");
        RpgRuntimeUtil.PlayNamedSfx(gameObject?.ContextScene, SfxPickup, "SfxPickup");
        return true;
    }

    private static string? NextOwned(List<string> owned, string current)
    {
        if (owned == null || owned.Count == 0)
            return null;
        int index = owned.FindIndex(item => string.Equals(item, current, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
            return owned[0];
        return owned[(index + 1) % owned.Count];
    }

    /// <summary>Melee swing wired to PlayerControllerComponent.OnFirePressed.</summary>
    public void Attack()
    {
        EnsureReferences();
        ResolveSlots();
        RefreshIfSlotsChanged();

        if (IsDialogueOpen || _attackCooldownRemaining > 0f)
            return;

        var sword = _sword ?? _swordSlot?.GetRow<SwordDataComponent>();
        if (sword == null)
            return;

        float attackSpeed = sword.AttackSpeed > 0f ? sword.AttackSpeed : 1f;
        _attackCooldownRemaining = 1f / attackSpeed;

        int damage = sword.Damage;
        if (sword.CritChance > 0f && _critRng.NextDouble() < sword.CritChance)
            damage = (int)Math.Round(damage * sword.CritMultiplier);

        float range = sword.Range > 0f ? sword.Range : EnemyHitRadius;
        string element = string.IsNullOrWhiteSpace(sword.Element) ? "None" : sword.Element;
        Vector2 origin = _transform?.WorldPosition ?? Vector2.Zero;
        Vector2 facing = FacingVector();
        var scene = gameObject?.ContextScene;

        // Visible melee slash in the facing direction.
        RpgRuntimeUtil.SpawnCombatFx(
            scene,
            "PlayerSlash",
            origin + facing * 18f,
            (float)Math.Atan2(facing.Y, facing.X),
            0,
            4,
            0.20f,
            1.05f,
            1.30f);

        if (scene?.Entities != null)
        {
            var entities = scene.Entities.GetSerializableEntities();
            var hit = new HashSet<ChaseEnemy>();
            foreach (var entity in entities)
            {
                if (entity == null || !entity.isActive)
                    continue;

                var enemy = entity.GetComponent<ChaseEnemy>();
                if (enemy == null || enemy.IsDead || !hit.Add(enemy))
                    continue;

                var enemyTransform = entity.GetComponent<TransformComponent>();
                if (enemyTransform == null)
                    continue;

                Vector2 toEnemy = enemyTransform.WorldPosition - origin;
                float distance = toEnemy.Length();
                if (distance > range)
                    continue;

                bool inFront = distance < 12f;
                if (!inFront)
                {
                    if (distance <= 0.0001f)
                        inFront = true;
                    else
                        inFront = Vector2.Dot(facing, toEnemy / distance) >= -0.25f;
                }

                if (!inFront)
                    continue;

                // Solid-tile occlusion: no hits through walls.
                if (RpgRuntimeUtil.SegmentCrossesSolid(scene, origin, enemyTransform.WorldPosition))
                    continue;

                enemy.TakeDamage(damage, element);
            }
        }

        RpgRuntimeUtil.PlayNamedSfx(scene, SfxSword, "SfxSword");
    }

    /// <summary>Ranged spell cast wired to PlayerControllerComponent.OnJumpPressed.</summary>
    public void CastSpell()
    {
        EnsureReferences();
        ResolveSlots();
        RefreshIfSlotsChanged();

        if (IsDialogueOpen || _spellCooldownRemaining > 0f)
            return;

        var spell = _spell ?? _spellSlot?.GetRow<SpellDataComponent>();
        if (spell == null || _mana < spell.ManaCost)
            return;

        _mana -= spell.ManaCost;
        _spellCooldownRemaining = spell.Cooldown;

        var scene = gameObject?.ContextScene;
        if (scene != null)
        {
            Vector2 direction = FacingVector();
            Vector2 origin = _transform?.WorldPosition ?? Vector2.Zero;
            Vector2 spawnPosition = origin + direction * 10f;
            string sheetPath = string.IsNullOrWhiteSpace(spell.IconSheet) ? SpellSheetPath : spell.IconSheet;

            // Authored prefab (doc 35 §7): presentation/layout lives in
            // Content/Assets/Prefabs/SpellProjectile.prefab; the spell row and
            // facing direction are applied to the spawned script component.
            var projectileGo = RpgRuntimeUtil.SpawnPrefab(scene, SpellPrefabName, spawnPosition);
            if (projectileGo == null)
            {
                // Missing prefab: refund the cast so mana is not lost to a
                // broken content install.
                _mana = Math.Min(_maxMana, _mana + spell.ManaCost);
                return;
            }

            var sprite = projectileGo.GetComponent<SpriteComponent>();
            if (sprite != null)
            {
                sprite.isUI = false;
                sprite.SpriteSheetPath = sheetPath;
                sprite.SliceIndex = spell.IconSlice;
                sprite.Colour = RpgRuntimeUtil.ToSpriteColour(spell.TintR, spell.TintG, spell.TintB);
            }

            var projectile = projectileGo.GetComponent<SpellProjectile>() ??
                             projectileGo.AddComponent<SpellProjectile>();
            projectile.Configure(spell, direction);
            projectile.SheetPath = sheetPath;
            if (!projectile.IsActive)
                projectile.IsActive = true;
        }

        RpgRuntimeUtil.PlayNamedSfx(scene, SfxSpell, "SfxSpell");
        SaveRunState();
        UpdateHud();
    }

    /// <summary>Applies mitigated damage and respawns at the captured spawn when lethal.</summary>
    public void TakeDamage(int amount, string element = "None")
    {
        EnsureReferences();
        ResolveSlots();
        RefreshIfSlotsChanged();

        if (IsDialogueOpen || IsInvulnerable)
            return;

        var armor = _armor ?? _armorSlot?.GetRow<ArmorDataComponent>();
        string incoming = string.IsNullOrWhiteSpace(element) ? "None" : element;

        float resistMult = 1f;
        if (armor != null &&
            IsElemental(armor.ElementResist) &&
            string.Equals(armor.ElementResist?.Trim(), incoming.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            resistMult = 0.5f;
        }

        int defense = armor?.Defense ?? 0;
        int final = Math.Max(1, (int)Math.Round(amount * resistMult) - defense);

        _health -= final;
        _invulnerabilityTimer = Math.Max(0f, InvulnerabilityDuration);
        var scene = gameObject?.ContextScene;
        Vector2 hurtPosition = _transform?.WorldPosition ?? Vector2.Zero;
        RpgRuntimeUtil.SpawnCombatFx(scene, "PlayerHurt", hurtPosition, 0f, 8, 4, 0.16f, 0.9f, 1.25f,
            new Vector3(255f, 135f, 125f));
        RpgRuntimeUtil.PlayNamedSfx(scene, SfxHit, "SfxHit");

        if (_health <= 0)
        {
            if (_transform != null && _spawnCaptured)
                _transform.WorldPosition = _spawnPosition;
            _health = Math.Clamp(_maxHealth, 0, int.MaxValue);
        }

        SaveRunState();
        UpdateHud();
    }

    public void HealToFull()
    {
        EnsureReferences();
        ResolveSlots();
        RefreshIfSlotsChanged();
        _health = Math.Max(0, _maxHealth);
        SaveRunState();
        UpdateHud();
    }

    public void RestoreMana()
    {
        EnsureReferences();
        ResolveSlots();
        RefreshIfSlotsChanged();
        _mana = Math.Max(0, _maxMana);
        _manaRegenAccumulator = 0f;
        SaveRunState();
        UpdateHud();
    }

    public void ShowMessage(string text, float seconds = 2.5f)
    {
        EnsureReferences();
        _hud?.ShowMessage(text, seconds);
    }

    /// <summary>Called by a dying enemy; bumps the kill counter and informs the active quest.</summary>
    public void NotifyEnemyDefeated(ChaseEnemy enemy)
    {
        RpgRunState.For(gameObject?.ContextScene).Kills++;
        var scene = gameObject?.ContextScene;
        string enemyName = enemy?.Row?.DisplayName ?? enemy?.gameObject?.Name ?? string.Empty;
        if (string.IsNullOrWhiteSpace(enemyName))
            return;

        RpgRuntimeUtil.FindComponent<QuestTracker>(scene)?.NotifyEnemyDefeated(enemyName);
    }

    /// <summary>Adds a sword row name to the session's owned-swords list (deduplicated).</summary>
    public void AddOwnedSword(string rowName)
        => RpgRunState.For(gameObject?.ContextScene).AddOwnedSword(rowName);

    /// <summary>Adds an armor row name to the session's owned-armor list (deduplicated).</summary>
    public void AddOwnedArmor(string rowName)
        => RpgRunState.For(gameObject?.ContextScene).AddOwnedArmor(rowName);

    /// <summary>Adds a spell row name to the session's owned-spells list (deduplicated).</summary>
    public void AddOwnedSpell(string rowName)
        => RpgRunState.For(gameObject?.ContextScene).AddOwnedSpell(rowName);

    /// <summary>Adds a relic row name to the session's owned-relics list (deduplicated).</summary>
    public void AddOwnedRelic(string rowName)
        => RpgRunState.For(gameObject?.ContextScene).AddOwnedRelic(rowName);

    public void AddOwned(SwordDataComponent? sword) => AddOwnedSword(sword?.DisplayName ?? string.Empty);
    public void AddOwned(ArmorDataComponent? armor) => AddOwnedArmor(armor?.DisplayName ?? string.Empty);
    public void AddOwned(SpellDataComponent? spell) => AddOwnedSpell(spell?.DisplayName ?? string.Empty);
    public void AddOwned(RelicDataComponent? relic) => AddOwnedRelic(relic?.DisplayName ?? string.Empty);

    public void AddOwned(DataComponent? row)
    {
        switch (row)
        {
            case SwordDataComponent sword:
                AddOwned(sword);
                break;
            case ArmorDataComponent armor:
                AddOwned(armor);
                break;
            case SpellDataComponent spell:
                AddOwned(spell);
                break;
            case RelicDataComponent relic:
                AddOwned(relic);
                break;
        }
    }

    public void CollectRelic(RelicDataComponent? relic)
        => CollectRelic(relic?.DisplayName ?? string.Empty);

    /// <summary>Adds a relic to the owned list, shows a pickup message and advances the quest.</summary>
    public void CollectRelic(string relicRowName)
    {
        if (string.IsNullOrWhiteSpace(relicRowName))
            return;

        AddOwnedRelic(relicRowName);
        ShowMessage($"Found {relicRowName}!");
        var scene = gameObject?.ContextScene;
        RpgRuntimeUtil.FindComponent<QuestTracker>(scene)?.NotifyCollected(relicRowName);
        RpgRuntimeUtil.PlayNamedSfx(scene, SfxPickup, "SfxPickup");
    }

    private void RefreshIfSlotsChanged()
    {
        if ((_swordSlot != null && _swordSlot.ChangeVersion != _observedSwordVersion) ||
            (_armorSlot != null && _armorSlot.ChangeVersion != _observedArmorVersion) ||
            (_spellSlot != null && _spellSlot.ChangeVersion != _observedSpellVersion))
        {
            ApplyLoadout();
        }
    }

    private void SaveRunState()
    {
        var run = RpgRunState.For(gameObject?.ContextScene);
        run.SwordRow = _sword?.DisplayName ?? _swordSlot?.RowName ?? string.Empty;
        run.ArmorRow = _armor?.DisplayName ?? _armorSlot?.RowName ?? string.Empty;
        run.SpellRow = _spell?.DisplayName ?? _spellSlot?.RowName ?? string.Empty;
        run.AddOwnedSword(run.SwordRow);
        run.AddOwnedArmor(run.ArmorRow);
        run.AddOwnedSpell(run.SpellRow);
        run.Health = _health;
        run.MaxHealth = _maxHealth;
        run.Mana = _mana;
        run.MaxMana = _maxMana;
    }

    private void UpdateHud()
    {
        EnsureHud();
        if (_hud == null)
            return;

        _hud.SetStats(_health, _maxHealth, _mana, _maxMana);
        _hud.SetEquipment(
            _sword?.DisplayName ?? _swordSlot?.RowName ?? string.Empty,
            _armor?.DisplayName ?? _armorSlot?.RowName ?? string.Empty,
            _spell?.DisplayName ?? _spellSlot?.RowName ?? string.Empty);

        if (_sword != null)
        {
            string sheet = string.IsNullOrWhiteSpace(_sword.IconSheet) ? IconSheetPath : _sword.IconSheet;
            _hud.SetEquipmentIcon("SwordIcon", sheet, _sword.IconSlice, _sword.TintR, _sword.TintG, _sword.TintB);
        }
        if (_armor != null)
        {
            string sheet = string.IsNullOrWhiteSpace(_armor.IconSheet) ? IconSheetPath : _armor.IconSheet;
            _hud.SetEquipmentIcon("ArmorIcon", sheet, _armor.IconSlice, _armor.TintR, _armor.TintG, _armor.TintB);
        }
        if (_spell != null)
        {
            string sheet = string.IsNullOrWhiteSpace(_spell.IconSheet) ? IconSheetPath : _spell.IconSheet;
            _hud.SetEquipmentIcon("SpellIcon", sheet, _spell.IconSlice, _spell.TintR, _spell.TintG, _spell.TintB);
        }
    }

    private void UpdateFacing(Vector2 move)
    {
        if (Math.Abs(move.X) > Math.Abs(move.Y))
            _facing = move.X < 0f ? "left" : "right";
        else if (Math.Abs(move.Y) > 0.0001f)
            _facing = move.Y < 0f ? "up" : "down";
        else if (Math.Abs(move.X) > 0.0001f)
            _facing = move.X < 0f ? "left" : "right";
    }

    private Vector2 FacingVector()
    {
        return _facing switch
        {
            "up" => new Vector2(0f, -1f),
            "left" => new Vector2(-1f, 0f),
            "right" => new Vector2(1f, 0f),
            _ => new Vector2(0f, 1f),
        };
    }

    private static void ApplySavedRow(DataLinkComponent? slot, string savedRow)
    {
        if (slot == null || string.IsNullOrWhiteSpace(savedRow))
            return;

        string previousName = slot.RowName;
        Guid previousId = slot.RowId;
        if (slot.SelectRow(savedRow))
            return;

        RestoreSlot(slot, previousName, previousId);
    }

    private static void RestoreSlot(DataLinkComponent slot, string previousName, Guid previousId)
    {
        if (previousId != Guid.Empty)
            slot.SelectRowById(previousId);
        else
            slot.SelectRow(previousName);
    }

    private static bool IsElemental(string? element)
    {
        return !string.IsNullOrWhiteSpace(element) &&
               !string.Equals(element!.Trim(), "None", StringComparison.OrdinalIgnoreCase);
    }
}
