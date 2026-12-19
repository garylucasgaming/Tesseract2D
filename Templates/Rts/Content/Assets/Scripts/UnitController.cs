#nullable enable
using System;
using System.Linq;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.GamePlay;
using Engine.Core.Gameplay.Pathfinding;
using Microsoft.Xna.Framework;

public enum UnitOrderState
{
    Idle,
    Move,
    Harvest,
    Return,
    Attack,
    Build,
}

/// <summary>
/// Per-unit order state machine + presenter for every RTS unit (Worker,
/// Soldier, Archer, Raider, Brute). Stats come from Units.database via the
/// entity's <see cref="DataLinkComponent"/>; movement uses the engine
/// <see cref="PathfinderComponent"/> (Tier 1/2 A*) or the shared
/// <see cref="FlowFieldComponent"/> (Tier 3 group movement).
/// </summary>
public class UnitController : ScriptComponent
{
    public string DatabaseName = "Units";
    public string FallbackRowName = "Worker";
    public float AggroRadius = 42f;
    public float HarvestRange = 28f;
    public float DepositRange = 30f;
    public float BuildRange = 26f;
    public float AttackAnimationDuration = 0.16f;
    public float AttackAnimationScaleX = 0.30f;
    public float AttackAnimationScaleY = 0.18f;

    public RtsUnitDataComponent? Row => _row;
    public string RowName => _rowName;
    public string DisplayName => _row?.DisplayName ?? _rowName;
    public string Faction => _faction;
    public string Role => _row?.Role ?? string.Empty;
    public bool IsPlayer => string.Equals(_faction, "Blue", StringComparison.OrdinalIgnoreCase);
    public int Hp => _hp;
    public int MaxHp => _maxHp;
    public bool IsDead => _dead;
    public UnitOrderState State => _state;
    public int Carry => _carry;
    public int CarryCapacity => _row?.CarryCapacity ?? 0;
    public GameObject? TargetEntity => _target;
    public bool IsSelected => _selected;
    public int Damage => _row?.Damage ?? 1;
    public float MoveSpeed => _row?.MoveSpeed ?? 60f;
    public float AttackRange => _row?.AttackRange ?? 14f;
    public bool UsesFlowField => _usingFlowField;
    public int IconsSlice => _row?.IconSlice ?? 0;
    public string IconSheet => _row?.IconSheet ?? "units";
    public float TintR => _row?.TintR ?? 1f;
    public float TintG => _row?.TintG ?? 1f;
    public float TintB => _row?.TintB ?? 1f;
    public bool AttackAnimationActive => _attackAnimTimer > 0f;
    public int AttackAnimationSerial => _attackAnimSerial;
    public float CurrentScaleX => _transform?.ScaleX ?? 1f;
    public float CurrentScaleY => _transform?.ScaleY ?? 1f;
    public bool IsCombatUnit =>
        string.Equals(Role, "Soldier", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(Role, "Archer", StringComparison.OrdinalIgnoreCase);

    private RtsUnitDataComponent? _row;
    private string _rowName = string.Empty;
    private string _faction = "Blue";
    private int _hp;
    private int _maxHp;
    private bool _dead;
    private bool _selected;
    private UnitOrderState _state = UnitOrderState.Idle;
    private bool _usingFlowField;
    private TransformComponent? _transform;
    private PathfinderComponent? _pathfinder;
    private FlowFieldComponent? _flow;
    private AgentAvoidanceComponent? _avoid;
    private SpriteComponent? _sprite;

    private GameObject? _target;
    private GameObject? _node;
    private Vector2 _moveTarget;
    private int _carry;
    private float _harvestAccumulator;
    private float _attackCooldownRemaining;
    private float _repathTimer;
    private float _buildSfxTimer;
    private float _harvestSfxTimer;
    private float _aggroTimer;
    private float _attackAnimTimer;
    private int _attackAnimSerial;
    private float _autoAcquireTimer;
    private Vector2 _stuckCheckPos;
    private float _stuckCheckTimer;
    private const float BaseUnitScale = 1f;

    private bool _initialized;

    public override void Start()
    {
        if (!IsActive) IsActive = true;
        EnsureInitialized();
    }

    /// <summary>Idempotent one-time setup; also called lazily so orders issued
    /// on the spawn frame (runtime prefabs) work before ScriptComponentSystem
    /// runs Start on the new entity.</summary>
    public void EnsureInitialized()
    {
        if (_initialized) return;
        var scene = gameObject?.ContextScene;
        if (scene == null || gameObject == null) return;
        _initialized = true;
        RtsRuntime.Ensure(scene);
        _transform = gameObject.GetComponent<TransformComponent>();
        if (_transform != null)
        {
            // Units are authored at scale 1; reset any mid-animation editor state.
            _attackAnimTimer = 0f;
            _transform.ScaleX = BaseUnitScale;
            _transform.ScaleY = BaseUnitScale;
        }
        _pathfinder = gameObject.GetComponent<PathfinderComponent>();
        _flow = gameObject.GetComponent<FlowFieldComponent>();
        _avoid = gameObject.GetComponent<AgentAvoidanceComponent>();
        _sprite = gameObject.GetComponent<SpriteComponent>();

        var slot = gameObject.GetComponent<DataLinkComponent>();
        var rowName = string.IsNullOrWhiteSpace(slot?.RowName) ? FallbackRowName : slot!.RowName;
        _row = slot?.GetRow<RtsUnitDataComponent>() ?? RtsRuntimeUtil.FindRow(scene, DatabaseName, rowName) as RtsUnitDataComponent;
        _rowName = _row?.DisplayName ?? rowName;
        if (_row != null)
        {
            _faction = _row.Faction;
            _maxHp = Math.Max(1, _row.MaxHp);
            _hp = _maxHp;
            ApplyPresentation();
            SyncMovementSettings();
        }
        else
        {
            _faction = "Blue";
            _maxHp = 10;
            _hp = _maxHp;
        }
    }

    private void ApplyPresentation()
    {
        if (_row == null) return;
        if (_sprite != null)
        {
            if (!string.IsNullOrWhiteSpace(_row.SpriteSheet) && _sprite.SpriteSheetPath != _row.SpriteSheet)
                _sprite.SpriteSheetPath = _row.SpriteSheet;
            if (_sprite.SliceIndex != _row.SpriteSlice)
                _sprite.SliceIndex = _row.SpriteSlice;
            _sprite.Colour = RtsRuntimeUtil.ToSpriteColour(_row.TintR, _row.TintG, _row.TintB);
        }
        if (_avoid != null)
            _avoid.Radius = 4.5f;
    }

    private void SyncMovementSettings()
    {
        var speed = MoveSpeed;
        if (_pathfinder != null)
        {
            _pathfinder.MoveSpeed = speed;
            _pathfinder.AllowDiagonals = true;
            _pathfinder.PathSmoothing = true;
            // Larger than the avoidance separation (2 * 4.5px): a unit ordered
            // onto a cell occupied by a friendly still completes instead of
            // grinding forever against the separation push.
            _pathfinder.StoppingDistance = 10f;
            _pathfinder.MovementMode = PathMovementMode.Kinematic;
            _pathfinder.AllowAgentOverlap = true;
        }
        if (_flow != null)
        {
            _flow.MoveSpeed = speed;
            _flow.AllowDiagonals = true;
            _flow.StoppingDistance = 2f;
            _flow.FieldsShared = true;
        }
    }

    public void SetSelected(bool selected) => _selected = selected;

    // ------------------------------------------------------------------
    // Orders
    // ------------------------------------------------------------------

    public void OrderMove(Vector2 worldTarget, bool useFlowField = false)
    {
        EnsureInitialized();
        if (_dead) return;
        _target = null;
        _node = null;
        _moveTarget = worldTarget;
        _pathfinder?.ClearTarget();
        _flow?.ClearTarget();
        _attackCooldownRemaining = 0f;
        _repathTimer = 0f;
        _stuckCheckPos = _transform?.WorldPosition ?? worldTarget;
        _stuckCheckTimer = 0.4f;

        if (useFlowField && _flow != null && (RtsRuntime.Find(gameObject?.ContextScene)?.UseFlowFields ?? true))
        {
            _usingFlowField = true;
            _flow.RequestWorldTarget(worldTarget);
            _state = UnitOrderState.Move;
        }
        else if (_pathfinder != null)
        {
            _usingFlowField = false;
            _pathfinder.RequestPath(worldTarget);
            _state = UnitOrderState.Move;
        }
        else
        {
            _state = UnitOrderState.Idle;
        }
    }

    public void OrderAttack(GameObject? target)
    {
        EnsureInitialized();
        if (_dead || target == null) return;
        _target = target;
        _node = null;
        _pathfinder?.ClearTarget();
        _flow?.ClearTarget();
        _usingFlowField = false;
        _attackCooldownRemaining = 0f;
        _repathTimer = 0f;
        _state = UnitOrderState.Attack;
    }

    public void OrderHarvest(GameObject? node)
    {
        EnsureInitialized();
        if (_dead || node == null) return;
        var crystal = node.GetComponent<CrystalNode>();
        if (crystal == null || crystal.IsDepleted) return;

        _node = node;
        _target = null;
        _pathfinder?.ClearTarget();
        _flow?.ClearTarget();
        _usingFlowField = false;
        _repathTimer = 0f;
        _state = UnitOrderState.Harvest;
    }

    public void OrderReturn()
    {
        EnsureInitialized();
        if (_dead) return;
        _target = null;
        _pathfinder?.ClearTarget();
        _flow?.ClearTarget();
        _usingFlowField = false;
        _repathTimer = 0f;
        _state = UnitOrderState.Return;
    }

    public void OrderBuild(GameObject? site)
    {
        EnsureInitialized();
        if (_dead || site == null) return;
        var producer = site.GetComponent<Producer>();
        if (producer == null) return;
        producer.EnsureInitialized();
        if (!producer.UnderConstruction) return;

        _target = site;
        _node = null;
        _pathfinder?.ClearTarget();
        _flow?.ClearTarget();
        _usingFlowField = false;
        _repathTimer = 0f;
        _state = UnitOrderState.Build;
    }

    public void OrderStop()
    {
        EnsureInitialized();
        if (_dead) return;
        _target = null;
        _node = null;
        _pathfinder?.ClearTarget();
        _flow?.ClearTarget();
        _usingFlowField = false;
        _attackCooldownRemaining = 0f;
        _state = UnitOrderState.Idle;
    }

    // ------------------------------------------------------------------
    // Tick
    // ------------------------------------------------------------------

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if (scene?.Context?.PlayState != true || _dead) return;
        if (RtsRuntimeUtil.IsPaused(scene)) return; // shell pause gates unit simulation
        EnsureInitialized();
        if (RtsRuntime.Ensure(scene)!.Phase != RtsPhase.Playing)
        {
            if (_state != UnitOrderState.Idle)
                OrderStop();
            return;
        }

        if (_attackCooldownRemaining > 0f)
            _attackCooldownRemaining -= FrameDt;
        if (_repathTimer > 0f)
            _repathTimer -= FrameDt;

        // Player combat units (Soldier/Archer) guard an area: when idle they
        // scan for nearby enemies and engage on their own instead of waiting
        // to be hit. Workers keep only their retaliate-when-attacked behavior.
        if (_state == UnitOrderState.Idle && IsPlayer && IsCombatUnit)
            TickIdleAutoAcquire(scene);

        switch (_state)
        {
            case UnitOrderState.Idle:
                break;
            case UnitOrderState.Move:
                TickMove(scene);
                break;
            case UnitOrderState.Harvest:
                TickHarvest(scene);
                break;
            case UnitOrderState.Return:
                TickReturn(scene);
                break;
            case UnitOrderState.Attack:
                TickAttack(scene);
                break;
            case UnitOrderState.Build:
                TickBuild(scene);
                break;
        }

        TickAttackAnimation();
        UpdateAvoidanceWeight();
    }

    private float FrameDt => DeltaTime;

    private void UpdateAvoidanceWeight()
    {
        if (_avoid == null) return;
        // Lower AgentAvoidanceComponent.Weight means a smaller share of each
        // overlap push (0 = immovable). Moving units therefore shoulder through
        // idle friends instead of being stopped by them; idle units yield.
        var targetWeight = _state == UnitOrderState.Idle ? 1f : 0.2f;
        if (MathF.Abs(_avoid.Weight - targetWeight) > 0.001f)
            _avoid.Weight = targetWeight;
    }

    private void TickIdleAutoAcquire(GameScene scene)
    {
        if (_transform == null) return;
        if (_autoAcquireTimer > 0f)
        {
            _autoAcquireTimer -= FrameDt;
            return;
        }
        _autoAcquireTimer = 0.2f;
        // Archers should notice enemies inside their shooting range even when
        // that reach extends past the shared melee aggro radius.
        var radius = MathF.Max(AggroRadius, AttackRange + 16f);
        var enemy = FindNearestEnemyTarget(scene, _transform.WorldPosition, radius);
        if (enemy != null)
            OrderAttack(enemy);
    }

    private void TriggerAttackAnimation()
    {
        _attackAnimTimer = MathF.Max(0.04f, AttackAnimationDuration);
        _attackAnimSerial++;
    }

    private void TickAttackAnimation()
    {
        if (_attackAnimTimer <= 0f || _transform == null) return;
        _attackAnimTimer -= FrameDt;
        if (_attackAnimTimer <= 0f)
        {
            _attackAnimTimer = 0f;
            _transform.ScaleX = BaseUnitScale;
            _transform.ScaleY = BaseUnitScale;
            return;
        }
        var duration = MathF.Max(0.04f, AttackAnimationDuration);
        var progress = 1f - Math.Clamp(_attackAnimTimer / duration, 0f, 1f);
        // Quick scale-up pop then back to normal: a readable one/two-frame melee crunch.
        var pulse = MathF.Sin(progress * MathF.PI);
        _transform.ScaleX = BaseUnitScale * (1f + AttackAnimationScaleX * pulse);
        _transform.ScaleY = BaseUnitScale * (1f + AttackAnimationScaleY * pulse);
    }

    private void TickMove(GameScene scene)
    {
        if (_usingFlowField && _flow != null)
        {
            if (_flow.State == FlowFieldState.Completed || _flow.State == FlowFieldState.Failed)
            {
                _flow.ClearTarget();
                _usingFlowField = false;
                _state = UnitOrderState.Idle;
                if (!IsPlayer) AcquireEnemyTarget(scene);
                return;
            }

            if (!IsPlayer)
            {
                _aggroTimer -= FrameDt;
                if (_aggroTimer <= 0f)
                {
                    _aggroTimer = 0.25f;
                    var enemyTarget = FindNearestBlueTarget(scene, _transform?.WorldPosition ?? Vector2.Zero, AggroRadius);
                    if (enemyTarget != null && enemyTarget != _target)
                    {
                        OrderAttack(enemyTarget);
                    }
                }
            }
            return;
        }

        if (_pathfinder == null) return;
        if (_pathfinder.State == PathState.Completed || _pathfinder.State == PathState.Failed)
        {
            _state = UnitOrderState.Idle;
            _stuckCheckTimer = 0f;
            if (!IsPlayer) AcquireEnemyTarget(scene);
            return;
        }

        // Safety net for a destination cell crowded by friendly bodies: if
        // the path is still Following but we have not actually moved for a
        // beat while already near the goal, settle here instead of jittering.
        if (_pathfinder.State == PathState.Following && _transform != null)
        {
            _stuckCheckTimer -= FrameDt;
            if (_stuckCheckTimer <= 0f)
            {
                _stuckCheckTimer = 0.4f;
                var current = _transform.WorldPosition;
                var movedSq = Vector2.DistanceSquared(current, _stuckCheckPos);
                _stuckCheckPos = current;
                if (movedSq < 4f && Vector2.DistanceSquared(current, _moveTarget) <= 24f * 24f)
                {
                    _pathfinder.ClearTarget();
                    _state = UnitOrderState.Idle;
                }
            }
        }
    }

    private void TickHarvest(GameScene scene)
    {
        if (_node == null || !_node.gameObjectAlive() || _node.GetComponent<CrystalNode>() is not { IsDepleted: false })
        {
            var replacement = FindNearestCrystal(scene, _transform?.WorldPosition ?? Vector2.Zero);
            if (replacement == null)
            {
                if (_carry > 0) OrderReturn();
                else OrderStop();
                return;
            }
            _node = replacement;
            _pathfinder?.ClearTarget();
            _repathTimer = 0f;
        }

        var crystal = _node!.GetComponent<CrystalNode>()!;
        var nodeTransform = _node.GetComponent<TransformComponent>();
        if (nodeTransform == null || _transform == null) return;

        var distance = Vector2.Distance(_transform.WorldPosition, nodeTransform.WorldPosition);
        if (distance > HarvestRange)
        {
            if (_pathfinder != null && (_pathfinder.State == PathState.Idle || _pathfinder.State == PathState.Completed || _pathfinder.State == PathState.Failed || _repathTimer <= 0f))
            {
                if (_pathfinder.State == PathState.Completed || _pathfinder.State == PathState.Failed)
                    _pathfinder.ClearTarget();
                if (_pathfinder.State == PathState.Idle)
                    _pathfinder.RequestPath(nodeTransform.WorldPosition);
                _repathTimer = 0.5f;
            }
            return;
        }

        // In range: stop moving and mine.
        _pathfinder?.ClearTarget();
        var rate = _row?.HarvestRate ?? 0f;
        if (rate <= 0f)
        {
            OrderStop();
            return;
        }
        _harvestAccumulator += rate * crystal.HarvestMultiplier * FrameDt;
        var whole = (int)MathF.Floor(_harvestAccumulator);
        if (whole > 0)
        {
            _harvestAccumulator -= whole;
            var capacity = Math.Max(1, _row?.CarryCapacity ?? 1);
            var room = capacity - _carry;
            var request = Math.Min(whole, room);
            if (request > 0)
            {
                var taken = crystal.TakeAmount(request);
                _carry += taken;
            }
            _harvestSfxTimer -= 0.5f;
            if (_harvestSfxTimer <= 0f)
            {
                _harvestSfxTimer = 0.8f;
                RtsRuntimeUtil.PlaySfx(scene, "SfxHarvest");
            }
        }

        if (_carry >= Math.Max(1, _row?.CarryCapacity ?? 1) || crystal.IsDepleted)
            OrderReturn();
    }

    private void TickReturn(GameScene scene)
    {
        if (_transform == null) return;
        var deposit = FindDeposit(scene);
        if (deposit == null)
        {
            OrderStop();
            return;
        }
        var depositTransform = deposit.GetComponent<TransformComponent>();
        if (depositTransform == null) return;

        // Buildings are large: the nearest walkable cell centre to a
        // footprint's centre sits (max footprint dimension * 8) px away, so
        // the deposit radius includes the half-extent — with registered
        // footprints the cells themselves are solid and the worker parks one
        // ring outside (doc 35 §4.2/§6.6).
        var depositProducer = deposit.GetComponent<Producer>();
        var depositRange = DepositRange + MathF.Max(
            depositProducer?.FootprintW ?? 1, depositProducer?.FootprintH ?? 1) * 8f;

        var distance = Vector2.Distance(_transform.WorldPosition, depositTransform.WorldPosition);
        if (distance <= depositRange)
        {
            _pathfinder?.ClearTarget();
            if (_carry > 0)
            {
                var runtime = RtsRuntime.Ensure(scene);
                if (runtime != null)
                {
                    runtime.Crystals += _carry;
                    runtime.CrystalsMined += _carry;
                }
                _carry = 0;
                RtsRuntimeUtil.PlaySfx(scene, "SfxDeposit");
            }
            _harvestAccumulator = 0f;

            if (_node != null && _node.gameObjectAlive() && _node.GetComponent<CrystalNode>() is { IsDepleted: false })
            {
                OrderHarvest(_node);
            }
            else
            {
                var next = FindNearestCrystal(scene, _transform.WorldPosition);
                if (next != null) OrderHarvest(next);
                else OrderStop();
            }
            return;
        }

        if (_pathfinder != null && _pathfinder.State == PathState.Idle)
            _pathfinder.RequestPath(depositTransform.WorldPosition);
        else if (_pathfinder != null && (_pathfinder.State == PathState.Completed || _pathfinder.State == PathState.Failed))
        {
            // Re-request in case the path ended just outside deposit range.
            _repathTimer -= FrameDt;
            if (_repathTimer <= 0f)
            {
                _pathfinder.ClearTarget();
                _pathfinder.RequestPath(depositTransform.WorldPosition);
                _repathTimer = 0.75f;
            }
        }
    }

    private void TickAttack(GameScene scene)
    {
        if (_target == null || !_target.gameObjectAlive() || IsTargetDead(_target))
        {
            _target = null;
            _pathfinder?.ClearTarget();
            _state = UnitOrderState.Idle;
            if (!IsPlayer) AcquireEnemyTarget(scene);
            return;
        }

        var targetTransform = _target.GetComponent<TransformComponent>();
        if (targetTransform == null || _transform == null) return;

        var distance = Vector2.Distance(_transform.WorldPosition, targetTransform.WorldPosition);
        var range = AttackRange;
        // Buildings are large: add their half-extent in pixels plus a small
        // margin so melee units standing on the adjacent cell can reach them
        // (a 4x4 footprint's nearest walkable cell centre is 40px from centre).
        var targetProducer = _target.GetComponent<Producer>();
        if (targetProducer != null)
            range += MathF.Max(targetProducer.FootprintW, targetProducer.FootprintH) * 8f + 4f;

        if (distance <= range)
        {
            _pathfinder?.ClearTarget();
            if (_attackCooldownRemaining <= 0f)
            {
                _attackCooldownRemaining = MathF.Max(0.2f, _row?.AttackCooldown ?? 1f);
                var damage = Math.Max(1, Damage);
                if (targetProducer != null)
                    targetProducer.TakeDamage(damage, gameObject);
                else
                {
                    var victim = _target.GetComponent<UnitController>();
                    victim?.TakeDamage(damage, gameObject);
                }
                TriggerAttackAnimation();
                RtsRuntimeUtil.PlaySfx(scene, _row?.AttackSound ?? "SfxHit");
            }
            return;
        }

        if (_pathfinder != null && _pathfinder.State == PathState.Idle)
        {
            _pathfinder.RequestPath(targetTransform.WorldPosition);
            _repathTimer = 0.35f;
        }
        else if (_pathfinder != null && (_pathfinder.State == PathState.Completed || _pathfinder.State == PathState.Failed || _repathTimer <= 0f))
        {
            _pathfinder.ClearTarget();
            _pathfinder.RequestPath(targetTransform.WorldPosition);
            _repathTimer = 0.35f;
        }
    }

    private void TickBuild(GameScene scene)
    {
        if (_target == null || !_target.gameObjectAlive())
        {
            OrderStop();
            return;
        }
        var producer = _target.GetComponent<Producer>();
        if (producer == null || producer.IsDestroyed || !producer.UnderConstruction)
        {
            // Site finished (or vanished): step off the new footprint if needed.
            _pathfinder?.ClearTarget();
            _state = UnitOrderState.Idle;
            _target = null;
            RelocateIfBlocked(scene);
            return;
        }

        var targetTransform = _target.GetComponent<TransformComponent>();
        if (targetTransform == null || _transform == null) return;
        var distance = Vector2.Distance(_transform.WorldPosition, targetTransform.WorldPosition);
        if (distance <= BuildRange + MathF.Max(producer.FootprintW, producer.FootprintH) * 3f)
        {
            _pathfinder?.ClearTarget();
            var rate = _row?.BuildRate ?? 0f;
            if (rate > 0f)
            {
                producer.AddBuildProgress(rate * FrameDt);
                _buildSfxTimer -= FrameDt;
                if (_buildSfxTimer <= 0f)
                {
                    _buildSfxTimer = 0.9f;
                    RtsRuntimeUtil.PlaySfx(scene, "SfxBuild");
                }
            }
            return;
        }

        if (_pathfinder != null && _pathfinder.State == PathState.Idle)
            _pathfinder.RequestPath(targetTransform.WorldPosition);
        else if (_pathfinder != null && (_pathfinder.State == PathState.Completed || _pathfinder.State == PathState.Failed))
        {
            _repathTimer -= FrameDt;
            if (_repathTimer <= 0f)
            {
                _pathfinder.ClearTarget();
                _pathfinder.RequestPath(targetTransform.WorldPosition);
                _repathTimer = 0.4f;
            }
        }
    }

    private void RelocateIfBlocked(GameScene scene)
    {
        var map = RtsRuntimeUtil.GetActiveMap(scene);
        if (map == null || _transform == null) return;
        var cell = RtsRuntimeUtil.WorldToCell(map, _transform.WorldPosition);
        if (cell.X < 0 || cell.Y < 0 || cell.X >= map.Width || cell.Y >= map.Height) return;
        if (!map.IsCellColliderSolid(cell.X, cell.Y)) return;

        var grid = new NavigationGrid(map);
        var nearest = AStarPathfinder.FindNearestWalkableCell(grid, cell, 6);
        if (nearest.HasValue)
            _transform.WorldPosition = RtsRuntimeUtil.CellCenter(map, nearest.Value.X, nearest.Value.Y);
    }

    // ------------------------------------------------------------------
    // Damage / death
    // ------------------------------------------------------------------

    public void TakeDamage(int amount, GameObject? attacker = null)
    {
        if (_dead) return;
        _hp = Math.Max(0, _hp - Math.Max(1, amount));
        if (_hp > 0)
        {
            if (IsPlayer && _state == UnitOrderState.Idle && attacker != null)
                OrderAttack(attacker);
            return;
        }
        Die();
    }

    private void Die()
    {
        _dead = true;
        _hp = 0;
        _selected = false;
        _pathfinder?.ClearTarget();
        _flow?.ClearTarget();
        _state = UnitOrderState.Idle;
        RtsRuntimeUtil.PlaySfx(gameObject?.ContextScene, "SfxDeath");
        if (_transform != null)
        {
            _transform.ScaleX = BaseUnitScale;
            _transform.ScaleY = BaseUnitScale;
        }
        if (_sprite != null)
            _sprite.Colour = new Vector3(100f, 100f, 100f);
        gameObject?.Destroy();
    }

    private static bool IsTargetDead(GameObject target)
    {
        var unit = target.GetComponent<UnitController>();
        if (unit != null) return unit.IsDead;
        var producer = target.GetComponent<Producer>();
        if (producer != null) return producer.IsDestroyed;
        var crystal = target.GetComponent<CrystalNode>();
        if (crystal != null) return crystal.IsDepleted;
        return false;
    }

    private void AcquireEnemyTarget(GameScene scene)
    {
        if (_transform == null) return;
        var target = FindNearestBlueTarget(scene, _transform.WorldPosition, AggroRadius * 1.6f);
        if (target == null)
            target = RtsRuntimeUtil.FindEntity(scene, "CommandCenter");
        if (target != null && !IsTargetDead(target))
            OrderAttack(target);
    }

    public static GameObject? FindNearestEnemyTarget(GameScene scene, Vector2 from, float maxDistance)
    {
        GameObject? bestUnit = null;
        var bestUnitDist = maxDistance * maxDistance;
        GameObject? bestBuilding = null;
        var bestBuildingDist = float.MaxValue;
        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null || !entity.isActive || entity._isDestroyed) continue;
            var transform = entity.GetComponent<TransformComponent>();
            if (transform == null) continue;

            var unit = entity.GetComponent<UnitController>();
            if (unit != null && !unit.IsPlayer && !unit.IsDead)
            {
                var dist = Vector2.DistanceSquared(from, transform.WorldPosition);
                if (dist < bestUnitDist)
                {
                    bestUnitDist = dist;
                    bestUnit = entity;
                }
                continue;
            }

            var producer = entity.GetComponent<Producer>();
            if (producer != null && !producer.IsPlayer && !producer.IsDestroyed && !producer.UnderConstruction)
            {
                var radius = maxDistance + MathF.Max(producer.FootprintW, producer.FootprintH) * 8f;
                var dist = Vector2.DistanceSquared(from, transform.WorldPosition);
                if (dist <= radius * radius && dist < bestBuildingDist)
                {
                    bestBuildingDist = dist;
                    bestBuilding = entity;
                }
            }
        }
        // Prefer live defenders over the enemy building behind them.
        return bestUnit ?? bestBuilding;
    }

    public static GameObject? FindNearestBlueTarget(GameScene scene, Vector2 from, float maxDistance)
    {
        GameObject? best = null;
        var bestDist = maxDistance * maxDistance;
        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null || !entity.isActive) continue;
            var unit = entity.GetComponent<UnitController>();
            var producer = entity.GetComponent<Producer>();
            bool isBlue = (unit != null && unit.IsPlayer && !unit.IsDead) ||
                          (producer != null && producer.IsPlayer && !producer.IsDestroyed && !producer.UnderConstruction);
            if (!isBlue) continue;
            var transform = entity.GetComponent<TransformComponent>();
            if (transform == null) continue;
            var dist = Vector2.DistanceSquared(from, transform.WorldPosition);
            if (producer != null)
            {
                // Buildings are easy to notice from further away.
                var radius = MathF.Max(producer.FootprintW, producer.FootprintH) * 8f + maxDistance * 0.5f;
                if (dist > radius * radius) continue;
            }
            if (dist < bestDist || (best == null && producer != null && dist <= (maxDistance * 2f) * (maxDistance * 2f)))
            {
                if (dist <= (maxDistance * 2f) * (maxDistance * 2f))
                {
                    best = entity;
                    bestDist = dist;
                }
            }
        }
        return best;
    }

    private GameObject? FindDeposit(GameScene scene)
    {
        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null || !entity.isActive) continue;
            var producer = entity.GetComponent<Producer>();
            if (producer != null && producer.IsPlayer && producer.IsDeposit && !producer.IsDestroyed)
                return entity;
        }
        return RtsRuntimeUtil.FindEntity(scene, "CommandCenter");
    }

    private GameObject? FindNearestCrystal(GameScene scene, Vector2 from)
    {
        GameObject? best = null;
        var bestDist = float.MaxValue;
        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null || !entity.isActive) continue;
            var crystal = entity.GetComponent<CrystalNode>();
            if (crystal == null || crystal.IsDepleted) continue;
            var transform = entity.GetComponent<TransformComponent>();
            if (transform == null) continue;
            var dist = Vector2.DistanceSquared(from, transform.WorldPosition);
            if (dist < bestDist)
            {
                bestDist = dist;
                best = entity;
            }
        }
        return best;
    }
}
