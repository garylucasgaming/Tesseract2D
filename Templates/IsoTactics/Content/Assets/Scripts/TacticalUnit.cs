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

    public void Initialize(GameScene scene)
    {
        if (IsInitialized)
            return;

        Stats = IsoTacticsRuntime.FindRow(scene, DatabaseName, UnitRow) as UnitDataComponent
                ?? new UnitDataComponent
                {
                    DisplayName = UnitRow,
                    ClassName = "Fighter",
                    Team = "Enemy",
                    MaxHp = 10,
                    Attack = 4,
                    Defense = 1,
                    MoveRange = 3,
                    AttackRangeMin = 1,
                    AttackRangeMax = 1,
                    Initiative = 4,
                };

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
