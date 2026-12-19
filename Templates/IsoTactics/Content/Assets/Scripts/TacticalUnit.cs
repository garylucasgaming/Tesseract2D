#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework;

/// <summary>
/// Scene script placed on every tactical combatant. Serialized fields bind the
/// entity to a row in <c>Units.database</c> and its deployment cell; runtime
/// state (HP, grid position, flash/hide) is reset from those bindings so the
/// encounter can be replayed without reloading the scene.
/// </summary>
public class TacticalUnit : ScriptComponent
{
    public string UnitRow = "Warden";
    public string DatabaseName = "Units";
    public int StartX;
    public int StartY;

    public UnitDataComponent Stats { get; private set; } = new UnitDataComponent();
    public int Hp { get; private set; }
    public int X { get; private set; }
    public int Y { get; private set; }
    public bool IsInitialized { get; private set; }

    /// <summary>
    /// True once Initialize resolved a real <see cref="UnitDataComponent"/> row.
    /// A unit whose row is missing or mistyped is never initialized and never
    /// joins the encounter; TurnSystem skips it with a diagnostic instead of
    /// fabricating an Enemy row.
    /// </summary>
    public bool HasValidRow { get; private set; }

    private bool _rowErrorLogged;

    public bool IsAlive => Hp > 0;
    public bool IsPlayer => string.Equals(Stats.Team, "Player", StringComparison.OrdinalIgnoreCase);
    public string DisplayName => Stats.DisplayName;
    public string ClassName => Stats.ClassName;
    public string ClassLabel => Stats.ClassName;

    private Vector3 _baseTint = new(255f, 255f, 255f);
    private float _flashRemaining;
    private float _baseScaleX = 1f;
    private float _baseScaleY = 1f;
    private bool _visualHidden;

    // ---- sprite layout ----------------------------------------------------
    // units.sprsheet was reverted to the 6-cell layout (128x176, one frame per
    // unit: 0=warden, 1=ranger, 2=pyromancer, 3=raider, 4=hexbow, 5=brute).
    // The per-direction/per-frame slice formula that targeted the old 240-cell
    // sheet is gone; the scene's authored SliceIndex is authoritative and the
    // runtime never re-slices unit sprites.
    private static readonly string[] RosterOrder = { "Warden", "Ranger", "Pyromancer", "Raider", "Hexbow", "Brute" };

    public void Initialize(GameScene scene)
    {
        if (IsInitialized)
            return;

        // Doc 35 §6.7: fail loudly on missing/mistyped unit rows. A broken
        // UnitRow reference used to silently spawn a generic Enemy; now the
        // unit is skipped with one visible error per entity instead.
        if (IsoTacticsRuntime.FindRow(scene, DatabaseName, UnitRow) is not UnitDataComponent row)
        {
            if (!_rowErrorLogged)
            {
                _rowErrorLogged = true;
                Engine.Core.Utilities.Log.Error(
                    $"[IsoTactics] Unit '{gameObject?.Name}' references missing or mistyped row '{UnitRow}' " +
                    $"in database '{DatabaseName}'. The unit is skipped -- add a UnitDataComponent row named '{UnitRow}'.");
            }
            HasValidRow = false;
            return;
        }
        Stats = row;
        HasValidRow = true;

        // units.sprsheet (reverted) is 6 cells, one frame per unit in roster
        // order — re-pin the sprite to this row's slice so stale or
        // out-of-range scene SliceIndex values can't fall back to drawing the
        // whole sheet. Unknown rows keep the authored scene slice.
        var rosterIndex = Array.IndexOf(RosterOrder, UnitRow);
        if (rosterIndex >= 0)
        {
            var unitSprite = gameObject.GetComponent<SpriteComponent>();
            if (unitSprite != null && string.Equals(unitSprite.SpriteSheetPath, "units", StringComparison.Ordinal)
                && unitSprite.SliceIndex != rosterIndex)
                unitSprite.SliceIndex = rosterIndex;
        }

        var transform = gameObject.GetComponent<TransformComponent>();
        if (transform != null)
        {
            _baseScaleX = transform.ScaleX;
            _baseScaleY = transform.ScaleY;
        }

        var sprite = gameObject.GetComponent<SpriteComponent>();
        if (sprite != null)
            _baseTint = new Vector3(sprite.Colour.X, sprite.Colour.Y, sprite.Colour.Z);

        IsInitialized = true;
        ResetForEncounter(scene);
    }

    public void ResetForEncounter(GameScene scene)
    {
        Hp = Stats.MaxHp;
        X = StartX;
        Y = StartY;
        _flashRemaining = 0f;
        _visualHidden = false;
        ApplyVisible(true);
        ApplyTint(_baseTint);
        SnapToGrid(scene);
    }

    public void SnapToGrid(GameScene scene)
    {
        var map = TurnSystem.GetActiveMap(scene);
        if (map == null)
            return;
        SetWorldPosition(IsoGrid.CellCenter(map, X, Y));
    }

    public void SetGridPosition(int x, int y)
    {
        X = x;
        Y = y;
    }

    public void SetWorldPosition(Vector2 world)
    {
        var transform = gameObject.GetComponent<TransformComponent>();
        if (transform == null)
            return;
        transform.X = world.X;
        transform.Y = world.Y;
        transform.XOffset = 0f;
        transform.YOffset = 0f;
    }

    /// <summary>No-op since the units sheet revert: the 6-cell sheet is one
    /// frame per unit, so there is no facing to derive. Kept for API
    /// compatibility with the turn system.</summary>
    public void FaceDirectionFromWorld(Vector2 delta)
    {
    }

    /// <summary>No-op since the units sheet revert: the 6-cell sheet has no
    /// baked attack frames. Kept for API compatibility with the turn system's
    /// attack sequence.</summary>
    public void BeginStrike(Vector2 targetWorld)
    {
    }

    /// <summary>No-op since the units sheet revert. Kept for API
    /// compatibility with the turn system.</summary>
    public void EndStrike()
    {
    }

    public Vector2 GetWorldPosition()
    {
        var transform = gameObject.GetComponent<TransformComponent>();
        return transform?.WorldPosition ?? Vector2.Zero;
    }

    public void TakeDamage(int amount)
    {
        Hp = Math.Max(0, Hp - Math.Max(0, amount));
    }

    public void Heal(int amount)
    {
        Hp = Math.Min(Stats.MaxHp, Hp + Math.Max(0, amount));
    }

    public void Flash(Vector3 tint, float seconds = 0.28f)
    {
        _flashRemaining = seconds;
        ApplyTint(tint);
    }

    public void TickVisual(float deltaTime)
    {
        if (_flashRemaining <= 0f)
            return;
        _flashRemaining -= deltaTime;
        if (_flashRemaining <= 0f)
        {
            _flashRemaining = 0f;
            ApplyTint(_baseTint);
        }
    }

    public void SetTint(Vector3 tint)
    {
        _baseTint = tint;
        if (_flashRemaining <= 0f)
            ApplyTint(tint);
    }

    public void SetVisible(bool visible)
    {
        _visualHidden = !visible;
        ApplyVisible(visible);
    }

    private void ApplyTint(Vector3 tint)
    {
        var sprite = gameObject.GetComponent<SpriteComponent>();
        if (sprite != null)
            sprite.Colour = tint;
    }

    private void ApplyVisible(bool visible)
    {
        var transform = gameObject.GetComponent<TransformComponent>();
        if (transform == null)
            return;
        transform.ScaleX = visible ? _baseScaleX : 0f;
        transform.ScaleY = visible ? _baseScaleY : 0f;
    }
}
