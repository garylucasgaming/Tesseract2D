using Editor.Backend.Commands;
using Editor.Backend.Scenes;
using Engine.Core.ECS;
using Engine.Core.GamePlay;
using Engine.Core.Utilities;

namespace Editor.Backend.Maps;

/// <summary>
/// Save-on-mutation persistence for editor map edits — the map-sidecar analogue
/// of the database commands' save-on-row-mutation (AddRow/SetField/RemoveRow
/// call Save at handler end): the trigger writes the live map's sibling sidecar
/// file, the same <c>&lt;Scene&gt;_&lt;Map&gt;.yaml</c> path
/// <c>SceneSerializer.SaveScene</c> writes, through
/// <see cref="EditorSceneSession.SaveMapSidecar"/>. A mid-session crash then
/// loses at most the last edit instead of everything since the last scene.save.
///
/// Trigger policy:
/// - dispatched map mutation commands save their mutated map(s) once at handler
///   end, so a bulk command (map.tile.values.set / map.tile.rect.fill) is
///   exactly one sidecar write and top-level dispatches write immediately.
/// - inside a command.batch the write defers to a <see cref="CommandBatchScope"/>
///   deferral so a whole batch costs one write per mutated map, flushed when the
///   dispatcher closes the batch scope. The write itself also forces
///   <c>Map.FlushPendingTileDataGridRebuild</c> first, so it can never persist a
///   stale grid no matter how the deferral registers against the batch's
///   grid-rebuild deferrals.
/// - viewport drag strokes mutate outside dispatched commands; MapToolService
///   debounces those to stroke commit (one write per stroke, never per cell).
///
/// The save is a plain file write: no undo entry and no dirty-state change, so
/// it never fights the undo journal, and scene.save remains the authoritative
/// scene flush (the scene .scene file is still only written there — a sidecar
/// for a map the stale scene file does not list yet is written but not
/// discovered until the next scene.save).
/// </summary>
internal sealed class MapSidecarAutoSave
{
    private readonly EditorSceneSession _session;
    private BatchDeferral? _pendingBatch;

    public MapSidecarAutoSave(EditorSceneSession session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
    }

    /// <summary>Persists one mutated map now, or defers the write to batch end inside a command.batch.</summary>
    public void Save(Map map)
    {
        ArgumentNullException.ThrowIfNull(map);
        var batch = CommandBatchScope.Current;
        if (batch is null)
        {
            _session.SaveMapSidecar(map);
            return;
        }

        var deferral = _pendingBatch;
        if (deferral is null)
        {
            deferral = new BatchDeferral(_session, () => _pendingBatch = null);
            _pendingBatch = deferral;
            // Key = deferral instance: unique per caller, so separate tool
            // services (map tool, ruleset tool) each get their own deferral.
            batch.Defer(deferral, () => deferral);
        }

        deferral.Track(map);
    }

    /// <summary>
    /// Retires the orphaned pre-rename sidecar of a just-renamed map (scene-YAML
    /// reference rewrite + old-file delete, see
    /// <see cref="EditorSceneSession.RetireRenamedMapSidecar"/>). Inside a
    /// command.batch the retire joins the same flush deferral as the sidecar
    /// save, so the old file is only removed after the renamed sidecar is on
    /// disk.
    /// </summary>
    public void Retire(string oldMapName, Map renamedMap)
    {
        ArgumentNullException.ThrowIfNull(renamedMap);
        var batch = CommandBatchScope.Current;
        if (batch is null)
        {
            _session.RetireRenamedMapSidecar(oldMapName, renamedMap.MapName);
            return;
        }

        var deferral = _pendingBatch;
        if (deferral is null)
        {
            deferral = new BatchDeferral(_session, () => _pendingBatch = null);
            _pendingBatch = deferral;
            // Key = deferral instance: unique per caller, so separate tool
            // services (map tool, ruleset tool) each get their own deferral.
            batch.Defer(deferral, () => deferral);
        }

        deferral.TrackRetire(oldMapName, renamedMap);
    }

    /// <summary>Persists every map in the scene (list-affecting mutations like map.reorder).</summary>
    public void SaveAll(GameScene scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        foreach (var map in scene.SceneMaps.ToArray())
        {
            Save(map);
        }
    }

    /// <summary>
    /// One flush per caller per command.batch: collects mutated maps and writes
    /// them all when the dispatcher closes the batch scope. A failing write is
    /// logged and skipped so one map's failure cannot strand the others' (or
    /// lose the batch result); the failed map keeps its previous sidecar, since
    /// the write never replaces the live file with a partial one.
    /// </summary>
    private sealed class BatchDeferral : IDisposable
    {
        private readonly EditorSceneSession _session;
        private readonly Action _onFlushed;
        private readonly HashSet<Map> _maps = new();
        private readonly List<(string OldMapName, Map RenamedMap)> _retires = new();

        public BatchDeferral(EditorSceneSession session, Action onFlushed)
        {
            _session = session ?? throw new ArgumentNullException(nameof(session));
            _onFlushed = onFlushed;
        }

        public void Track(Map map)
        {
            if (map is not null)
            {
                _maps.Add(map);
            }
        }

        public void TrackRetire(string oldMapName, Map renamedMap)
        {
            if (renamedMap is not null)
            {
                _retires.Add((oldMapName, renamedMap));
            }
        }

        public void Dispose()
        {
            _onFlushed();

            var maps = _maps.ToArray();
            _maps.Clear();
            foreach (var map in maps)
            {
                try
                {
                    _session.SaveMapSidecar(map);
                }
                catch (Exception ex)
                {
                    Log.Warning(
                        $"command.batch map-sidecar save failed for '{map.MapName}': {ex.Message}",
                        source: "MapSidecarAutoSave");
                }
            }

            // Retires run AFTER the renamed sidecars are on disk, so the old
            // file is never removed before its replacement exists.
            var retires = _retires.ToArray();
            _retires.Clear();
            foreach (var (oldMapName, renamedMap) in retires)
            {
                try
                {
                    _session.RetireRenamedMapSidecar(oldMapName, renamedMap.MapName);
                }
                catch (Exception ex)
                {
                    Log.Warning(
                        $"command.batch map-sidecar retire for '{renamedMap.MapName}' failed: {ex.Message}",
                        source: "MapSidecarAutoSave");
                }
            }
        }
    }
}
