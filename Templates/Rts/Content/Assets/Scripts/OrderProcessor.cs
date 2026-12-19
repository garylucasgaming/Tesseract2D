#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;

/// <summary>
/// Contextual order processor: RMB ground = move, crystal = harvest, enemy =
/// attack, deposit = return, own site = resume build; Stop (S); B = build
/// Barracks (Worker selected); 1/2/3 = train Worker/Soldier/Archer (producer
/// selected); F1 switches multi-unit move orders between shared flow fields
/// and per-unit A*; command card button methods mirror every order (GameEvent
/// target).
/// </summary>
public class OrderProcessor : ScriptComponent
{
    public string RestartSceneName = "Skirmish";

    public string LastOrder { get; private set; } = string.Empty;
    public int OrdersIssued { get; private set; }
    public int LastMoveUsedFlowField { get; private set; }

    private float _orderSfxTimer;
    private DateTime _restartArmedAt = DateTime.MinValue;
    private const double RestartConfirmSeconds = 5;

    public override void Start()
    {
        if (!IsActive) IsActive = true;
        RtsRuntime.Ensure(gameObject?.ContextScene);
    }

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if (scene?.Context?.PlayState != true) return;
        var runtime = RtsRuntime.Ensure(scene);
        if (runtime == null) return;

        // Professional shell (plan doc 35 §8): while the pause overlay owns
        // gameplay no order/command input is processed at all.
        if (RtsRuntimeUtil.IsPaused(scene)) return;

        if (_orderSfxTimer > 0f) _orderSfxTimer -= FrameDt;

        if (runtime.Phase != RtsPhase.Playing)
        {
            // Restart on the end screens requires explicit confirmation
            // (plan doc 35 §8.5): the first press only arms it.
            if (Input.WasPressed("Restart"))
            {
                var now = DateTime.UtcNow;
                if ((now - _restartArmedAt).TotalSeconds > RestartConfirmSeconds)
                {
                    _restartArmedAt = now;
                    RtsRuntimeUtil.ShowMessage(scene, "Press Restart again to confirm the restart", 3f);
                }
                else
                {
                    scene.RequestSceneChange(RestartSceneName);
                }
            }
            return;
        }

        if (Input.WasPressed("ToggleFlow"))
        {
            runtime.ToggleFlowFields();
            LastOrder = runtime.UseFlowFields ? "ToggleFlow:Flow" : "ToggleFlow:AStar";
            OrdersIssued++;
            RtsRuntimeUtil.PlaySfx(scene, "SfxSelect");
        }

        if (Input.WasPressed("ToggleDebug"))
        {
            runtime.ToggleDebugOverlay();
            LastOrder = runtime.ShowDebugOverlay ? "ToggleDebug:On" : "ToggleDebug:Off";
            OrdersIssued++;
            RtsRuntimeUtil.PlaySfx(scene, "SfxSelect");
        }

        if (Input.WasPressed("Stop"))
            CommandStop();

        // Context hotkeys mirror the visible command card: B starts Barracks
        // placement while a Worker is selected, and 1/2/3 queue Worker /
        // Soldier / Archer while a production building that can train that
        // unit is selected. Ignored mid-placement.
        var placing = RtsRuntimeUtil.FindComponent<RtsBuildPlacer>(scene) is { IsPlacing: true };
        if (!placing)
        {
            if (Input.WasPressed("BuildHotkey") && SelectionHasWorker(scene))
                CommandBuildBarracks();
            if (Input.WasPressed("TrainWorker") && SelectionCanTrain(scene, "Worker"))
                CommandTrainWorker();
            if (Input.WasPressed("TrainSoldier") && SelectionCanTrain(scene, "Soldier"))
                CommandTrainSoldier();
            if (Input.WasPressed("TrainArcher") && SelectionCanTrain(scene, "Archer"))
                CommandTrainArcher();
        }

        if (RtsRuntimeUtil.CommandPressedEdge())
        {
            var input = Input.Current;
            if (input != null)
            {
                var mouseScreen = input.MousePosition;
                if (!RtsRuntimeUtil.IsPointerOverHud(scene, mouseScreen))
                {
                    var placer = RtsRuntimeUtil.FindComponent<RtsBuildPlacer>(scene);
                    if (placer == null || !placer.IsPlacing)
                    {
                        var world = RtsRuntimeUtil.ScreenToWorld(scene, mouseScreen);
                        IssueContextualOrderAtWorld(world);
                    }
                }
            }
        }
    }

    private float FrameDt => DeltaTime;

    private SelectionManager? Selection(GameScene scene) => RtsRuntimeUtil.FindComponent<SelectionManager>(scene);

    private bool SelectionHasWorker(GameScene scene)
    {
        var selection = Selection(scene);
        if (selection == null) return false;
        foreach (var go in selection.Selected)
        {
            var unit = go?.GetComponent<UnitController>();
            if (unit != null && unit.IsPlayer && !unit.IsDead &&
                string.Equals(unit.Role, "Worker", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private bool SelectionCanTrain(GameScene scene, string unitRowName)
    {
        foreach (var go in SelectedProducers(scene))
        {
            if (go.GetComponent<Producer>()?.CanTrain(unitRowName) == true)
                return true;
        }
        return false;
    }

    private List<GameObject> SelectedUnits(GameScene scene)
    {
        var list = new List<GameObject>();
        var selection = Selection(scene);
        if (selection == null) return list;
        foreach (var go in selection.Selected)
        {
            if (go != null && go.GetComponent<UnitController>() is { IsPlayer: true, IsDead: false })
                list.Add(go);
        }
        return list;
    }

    /// <summary>Grid slot offset (one tile apart) for a unit in a multi-unit A* move.</summary>
    private static Vector2 FormationOffset(int index, int count)
    {
        if (count <= 1) return Vector2.Zero;
        var cols = Math.Min(4, (int)MathF.Ceiling(MathF.Sqrt(count)));
        var col = index % cols;
        var row = index / cols;
        const float spacing = 16f;
        return new Vector2(
            (col - (cols - 1) * 0.5f) * spacing,
            (row - 0.5f * ((int)MathF.Ceiling(count / (float)cols) - 1)) * spacing);
    }

    private List<GameObject> SelectedProducers(GameScene scene)
    {
        var list = new List<GameObject>();
        var selection = Selection(scene);
        if (selection == null) return list;
        foreach (var go in selection.Selected)
        {
            if (go != null && go.GetComponent<Producer>() is { IsPlayer: true, IsDestroyed: false, UnderConstruction: false })
                list.Add(go);
        }
        return list;
    }

    private GameObject? FindEntityAtWorld(GameScene scene, Vector2 world, bool requireTargetOnly = false)
    {
        GameObject? best = null;
        var bestDist = float.MaxValue;
        var map = RtsRuntimeUtil.GetActiveMap(scene);
        if (map == null) return null;

        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null || !entity.isActive || entity._isDestroyed) continue;
            var transform = entity.GetComponent<TransformComponent>();
            if (transform == null) continue;

            // Crystal nodes
            var crystal = entity.GetComponent<CrystalNode>();
            if (crystal != null && !crystal.IsDepleted)
            {
                var dist = Vector2.DistanceSquared(world, transform.WorldPosition);
                if (dist <= 14f * 14f && dist < bestDist)
                {
                    best = entity; bestDist = dist;
                }
                continue;
            }

            // Units (enemy or own deposit point etc.)
            var unit = entity.GetComponent<UnitController>();
            if (unit != null && !unit.IsDead)
            {
                if (requireTargetOnly && unit.IsPlayer) continue;
                var dist = Vector2.DistanceSquared(world, transform.WorldPosition);
                if (dist <= 14f * 14f && dist < bestDist)
                {
                    best = entity; bestDist = dist;
                }
                continue;
            }

            // Buildings
            var producer = entity.GetComponent<Producer>();
            if (producer != null && !producer.IsDestroyed)
            {
                if (producer.PlacementCellX >= 0 && producer.PlacementCellY >= 0)
                {
                    var left = map.Origin.X + producer.PlacementCellX * map.TileSize;
                    var top = map.Origin.Y + producer.PlacementCellY * map.TileSize;
                    var right = left + producer.FootprintW * map.TileSize;
                    var bottom = top + producer.FootprintH * map.TileSize;
                    if (world.X >= left && world.X <= right && world.Y >= top && world.Y <= bottom)
                    {
                        var dist = Vector2.DistanceSquared(world, transform.WorldPosition);
                        if (dist < bestDist)
                        {
                            best = entity; bestDist = dist;
                        }
                    }
                }
            }
        }
        return best;
    }

    /// <summary>Resolves and issues a contextual order at a scene-space point.</summary>
    public bool IssueContextualOrderAtWorld(Vector2 world)
    {
        var scene = gameObject?.ContextScene;
        if (scene == null) return false;
        var units = SelectedUnits(scene);
        if (units.Count == 0)
            return false;

        var target = FindEntityAtWorld(scene, world);
        if (target != null)
        {
            var targetUnit = target.GetComponent<UnitController>();
            var targetProducer = target.GetComponent<Producer>();
            var targetCrystal = target.GetComponent<CrystalNode>();

            if (targetCrystal != null && !targetCrystal.IsDepleted)
            {
                var any = false;
                foreach (var go in units)
                {
                    var unit = go.GetComponent<UnitController>()!;
                    if (!string.Equals(unit.Role, "Worker", StringComparison.OrdinalIgnoreCase)) continue;
                    unit.OrderHarvest(target);
                    any = true;
                }
                if (any)
                {
                    LastOrder = "Harvest";
                    OrdersIssued++;
                    RtsRuntimeUtil.ShowMessage(scene, "Harvest crystal");
                    RtsRuntimeUtil.PlaySfx(scene, "SfxSelect");
                    return true;
                }
            }

            if (targetUnit != null && !targetUnit.IsPlayer && !targetUnit.IsDead)
            {
                foreach (var go in units)
                    go.GetComponent<UnitController>()!.OrderAttack(target);
                LastOrder = "Attack";
                OrdersIssued++;
                RtsRuntimeUtil.ShowMessage(scene, $"Attack {targetUnit.DisplayName}");
                RtsRuntimeUtil.PlaySfx(scene, "SfxSelect");
                return true;
            }

            if (targetProducer != null && !targetProducer.IsPlayer && !targetProducer.IsDestroyed)
            {
                foreach (var go in units)
                    go.GetComponent<UnitController>()!.OrderAttack(target);
                LastOrder = "Attack";
                OrdersIssued++;
                RtsRuntimeUtil.ShowMessage(scene, $"Attack {targetProducer.DisplayName}");
                RtsRuntimeUtil.PlaySfx(scene, "SfxSelect");
                return true;
            }

            if (targetProducer != null && targetProducer.IsPlayer && targetProducer.UnderConstruction)
            {
                var any = false;
                foreach (var go in units)
                {
                    var unit = go.GetComponent<UnitController>()!;
                    if (!string.Equals(unit.Role, "Worker", StringComparison.OrdinalIgnoreCase)) continue;
                    unit.OrderBuild(target);
                    any = true;
                }
                if (any)
                {
                    LastOrder = "Build";
                    OrdersIssued++;
                    RtsRuntimeUtil.ShowMessage(scene, "Resume construction");
                    return true;
                }
            }

            if (targetProducer != null && targetProducer.IsPlayer && targetProducer.IsDeposit)
            {
                var any = false;
                foreach (var go in units)
                {
                    var unit = go.GetComponent<UnitController>()!;
                    if (!string.Equals(unit.Role, "Worker", StringComparison.OrdinalIgnoreCase)) continue;
                    unit.OrderReturn();
                    any = true;
                }
                if (any)
                {
                    LastOrder = "Return";
                    OrdersIssued++;
                    RtsRuntimeUtil.ShowMessage(scene, "Return crystals to Command Center");
                    return true;
                }
            }
        }

        IssueMoveForSelection(world);
        return true;
    }

    public bool IssueMoveForSelection(Vector2 world)
    {
        var scene = gameObject?.ContextScene;
        if (scene == null) return false;
        var units = SelectedUnits(scene);
        if (units.Count == 0) return false;

        // Single-unit moves always use Tier 1/2 A*; multi-unit moves use the
        // F1-selected tier (shared flow field by default, per-unit A* when off).
        var useFlow = units.Count > 1 && RtsRuntime.Ensure(scene)!.UseFlowFields;
        if (useFlow)
        {
            // One shared field: every follower samples the same gradient, and
            // entering the target cell counts as arrival so they spread out
            // around it instead of fighting over a single exact point.
            foreach (var go in units)
                go.GetComponent<UnitController>()!.OrderMove(world, true);
        }
        else
        {
            // Per-unit A*: give each unit its own cell slot around the click so
            // stacked units don't all path to (and jam on) the same waypoint.
            for (var i = 0; i < units.Count; i++)
            {
                var destination = world + FormationOffset(i, units.Count);
                units[i].GetComponent<UnitController>()!.OrderMove(destination, false);
            }
        }

        LastMoveUsedFlowField = useFlow ? units.Count : 0;
        LastOrder = useFlow ? "GroupMoveFlow" : (units.Count > 1 ? "GroupMoveAStar" : "MoveAStar");
        OrdersIssued++;
        RtsRuntimeUtil.PlaySfx(scene, "SfxSelect");
        return true;
    }

    // ------------------------------------------------------------------
    // Command card GameEvent methods (parameterless public void)
    // ------------------------------------------------------------------

    public void CommandStop()
    {
        var scene = gameObject?.ContextScene;
        if (scene == null) return;
        var selection = Selection(scene);
        if (selection == null) return;
        var any = false;
        foreach (var go in selection.Selected)
        {
            var unit = go?.GetComponent<UnitController>();
            if (unit != null && unit.IsPlayer && !unit.IsDead)
            {
                unit.OrderStop();
                any = true;
            }
        }
        if (any)
        {
            LastOrder = "Stop";
            OrdersIssued++;
            RtsRuntimeUtil.ShowMessage(scene, "Stop");
        }
    }

    public void CommandBuildBarracks()
    {
        var scene = gameObject?.ContextScene;
        if (scene == null) return;
        var units = SelectedUnits(scene);
        GO:
        foreach (var go in units)
        {
            var unit = go.GetComponent<UnitController>()!;
            if (!string.Equals(unit.Role, "Worker", StringComparison.OrdinalIgnoreCase)) continue;
            var placer = RtsRuntimeUtil.FindComponent<RtsBuildPlacer>(scene);
            if (placer != null && placer.BeginPlacement("Barracks", go))
            {
                LastOrder = "BuildBarracks";
                OrdersIssued++;
            }
            return;
        }
        RtsRuntimeUtil.ShowMessage(scene, "Select a Worker to build");
        RtsRuntimeUtil.PlaySfx(scene, "SfxDenied");
    }

    public void CommandTrainWorker() => TrainFromSelection("Worker");
    public void CommandTrainSoldier() => TrainFromSelection("Soldier");
    public void CommandTrainArcher() => TrainFromSelection("Archer");

    private void TrainFromSelection(string unitRowName)
    {
        var scene = gameObject?.ContextScene;
        if (scene == null) return;
        var producers = SelectedProducers(scene);
        if (producers.Count == 0)
        {
            RtsRuntimeUtil.ShowMessage(scene, "Select a production building");
            RtsRuntimeUtil.PlaySfx(scene, "SfxDenied");
            return;
        }
        var producer = producers[0].GetComponent<Producer>()!;
        if (producer.EnqueueTrain(unitRowName))
        {
            LastOrder = "Train" + unitRowName;
            OrdersIssued++;
        }
    }
}
