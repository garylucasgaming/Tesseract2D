using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework.Content;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Engine.Core.ECS.Systems
{
    /// <summary>
    /// Advances every <see cref="AnimTreeComponent"/> while the simulation plays.
    /// SystemsManager registers it right after <see cref="AnimationSystem"/> (same
    /// FrameUpdate bucket), so on state entry it drives the entity's existing
    /// <see cref="AnimationComponent"/> (Frames/Fps/Loop/Speed/Playing) and the
    /// animation system has already stepped for this tick. Transitions evaluate
    /// trigger, component-data conditions (cached-reflection getters), timers,
    /// completion/exit-time and any-state edges in priority order; per-cell
    /// GameEvents fire from the wrap-aware CurrentFrame diff this system diffs
    /// right after <see cref="TrackProgress"/>.
    /// </summary>
    public class AnimTreeSystem : GameSystem
    {
        private sealed class PlaybackTrack
        {
            public AnimTree? Tree;
            public string TreePath = string.Empty;
            public bool LoadFailed;
            public Spritesheet? Sheet;
            public string SheetPath = string.Empty;
            public int LastObservedFrame;

            /// <summary>Cumulative frames advanced since state entry (wrap-aware), normalized against the frame count for exit time.</summary>
            public float FramesPlayed;

            /// <summary>Frames the last TrackProgress diff advanced (consumed by FireCellEvents; 0 means nothing crossed).</summary>
            public int LastAdvanced;

            /// <summary>Seconds the current state has been active — the timer transition gate.</summary>
            public float TimeInSeconds;

            public bool WarnedNoAnim;
            public bool WarnedNoSheet;
            public bool WarnedNoStates;
        }

        private readonly Dictionary<AnimTreeComponent, PlaybackTrack> _tracks = new();
        private ContentManager? _content;

        public override IComponentQuery RequiredComponents { get; set; }

        /// <summary>
        /// Resolves a .sprsheet key to a sheet for states with an empty Frames
        /// list (all cells). The default reads through the ContentManager handed
        /// to <see cref="SetContentManager"/>; hosts and tests can inject a
        /// resolver, exactly like AnimationSystem.SheetResolver.
        /// </summary>
        public Func<string, Spritesheet?>? SheetResolver { get; set; }

        public AnimTreeSystem(Func<string, Spritesheet?>? sheetResolver = null)
        {
            RequiredComponents = Query.Has<AnimTreeComponent>();
            UsedInEditor = false;
            UpdatePolicy = SystemUpdatePolicy.FrameUpdate;
            SheetResolver = sheetResolver;
        }

        /// <summary>Wired by SystemsManager.Render, like AnimationSystem's ContentManager.</summary>
        public void SetContentManager(ContentManager content) => _content = content;

        public override void Update(HashSet<GameObject> gameObjects, float deltaTime)
        {
            if (ContextScene?.Context.PlayState != true)
                return;

            var live = new HashSet<AnimTreeComponent>();
            foreach (var entity in gameObjects)
            {
                var component = entity.GetComponent<AnimTreeComponent>();
                if (component is null || !component.isEnabled)
                    continue;

                live.Add(component);
                var track = GetTrack(component);

                var animation = entity.GetComponent<AnimationComponent>();
                if (animation is null)
                {
                    if (!track.WarnedNoAnim)
                    {
                        track.WarnedNoAnim = true;
                        Utilities.Log.Warning($"[AnimTree] '{EntityName(component)}' has an AnimTreeComponent but no AnimationComponent to drive.");
                    }
                    continue;
                }

                // AutoPlay arms the tree whenever play mode runs and nothing
                // stopped it on purpose; a deliberate Stop keeps it down.
                if (!component.IsPlaying)
                {
                    if (component.AutoPlay && !component.StoppedByRequest)
                        component.Play();
                    else
                    {
                        ResetTrack(track);
                        continue;
                    }
                }

                if (!string.Equals(track.TreePath, component.AnimTreePath, StringComparison.OrdinalIgnoreCase))
                    ResetTrack(track, component.AnimTreePath);

                if (track.Tree is null && !track.LoadFailed)
                    LoadTree(component, track);

                if (track.Tree is null)
                    continue;

                var state = track.Tree.FindState(component.CurrentStateId);
                if (state is null)
                {
                    // Fresh start (Play() just cleared the id, or the current
                    // state vanished from the tree): enter the entry state,
                    // falling back to the first one.
                    state = track.Tree.FindState(track.Tree.EntryStateId) ?? track.Tree.States.FirstOrDefault();
                    if (state is null)
                    {
                        if (!track.WarnedNoStates)
                        {
                            track.WarnedNoStates = true;
                            Utilities.Log.Warning($"[AnimTree] Tree '{track.TreePath}' has no states; nothing to play.");
                        }
                        continue;
                    }

                    EnterState(component, animation, state, track);
                }

                // Timer gate: seconds the current state has been active; state
                // entry (above, or from a transition below) restarts it.
                track.TimeInSeconds += deltaTime;

                TrackProgress(animation, state, track);
                FireCellEvents(entity, component, state, track);
                EvaluateTransitions(component, animation, state, track);
            }

            // Drop tracking for entities that left the query (destroyed/disabled).
            foreach (var stale in _tracks.Keys.Where(key => !live.Contains(key)).ToList())
                _tracks.Remove(stale);
        }

        private PlaybackTrack GetTrack(AnimTreeComponent component)
        {
            if (!_tracks.TryGetValue(component, out var track))
            {
                track = new PlaybackTrack();
                _tracks[component] = track;
            }
            return track;
        }

        private static void ResetTrack(PlaybackTrack track, string? treePath = null)
        {
            track.Tree = null;
            track.LoadFailed = false;
            track.Sheet = null;
            track.SheetPath = string.Empty;
            track.FramesPlayed = 0f;
            track.LastObservedFrame = 0;
            track.LastAdvanced = 0;
            track.TimeInSeconds = 0f;
            track.WarnedNoSheet = false;
            track.WarnedNoStates = false;
            track.TreePath = treePath ?? track.TreePath;
        }

        private void LoadTree(AnimTreeComponent component, PlaybackTrack track)
        {
            track.TreePath = component.AnimTreePath;
            track.Tree = component.TryGetAnimTree(out var tree, ContextScene?.Context) ? tree : null;
            track.LoadFailed = track.Tree is null;
            // TryGetAnimTree already logged a warning for the missing/broken file.
        }

        /// <summary>
        /// State entry: the tree owns playback while playing — the state's sheet
        /// and frames are authoritative; null overrides keep the animation's
        /// current values (the authored semantics of AnimTreeState).
        /// </summary>
        private static void EnterState(AnimTreeComponent component, AnimationComponent animation, AnimTreeState state, PlaybackTrack track)
        {
            component.BeginState(state.Id);

            animation.SpriteSheetPath = state.SheetPath;
            animation.Frames = new List<int>(state.Frames);
            if (state.Fps.HasValue)
                animation.Fps = state.Fps.Value;
            if (state.Loop.HasValue)
                animation.Loop = state.Loop.Value;
            if (state.Speed.HasValue)
                animation.Speed = state.Speed.Value;
            animation.CurrentFrame = 0;
            animation.Playing = true;

            track.Sheet = null;
            track.SheetPath = string.Empty;
            track.LastObservedFrame = 0;
            track.FramesPlayed = 0f;
            track.LastAdvanced = 0;
            track.TimeInSeconds = 0f;
        }

        /// <summary>
        /// Accumulates how far the animation has played since state entry. Runs
        /// after AnimationSystem, so <see cref="AnimationComponent.CurrentFrame"/>
        /// is post-step; the delta is wrap-aware because looping sheets wrap back
        /// to 0 and AnimationSystem may advance several frames in one tick.
        /// </summary>
        private void TrackProgress(AnimationComponent animation, AnimTreeState state, PlaybackTrack track)
        {
            var frameCount = ResolveFrameCount(state, track);
            var current = animation.CurrentFrame;

            if (frameCount <= 0)
            {
                track.LastObservedFrame = current;
                return;
            }

            if (current != track.LastObservedFrame)
            {
                var advanced = current > track.LastObservedFrame
                    ? current - track.LastObservedFrame
                    : animation.Loop
                        ? frameCount - track.LastObservedFrame + current
                        : frameCount - track.LastObservedFrame;
                track.FramesPlayed += advanced;
                track.LastObservedFrame = current;
                track.LastAdvanced = advanced; // consumed by FireCellEvents below
            }

            // A non-looping animation AnimationSystem stopped has played everything.
            // The completion clamp is bookkeeping only: it must not fire cell
            // events, so LastAdvanced stays 0 on ticks that only clamp.
            if (!animation.Playing && !animation.Loop)
                track.FramesPlayed = Math.Max(track.FramesPlayed, frameCount);
        }

        /// <summary>
        /// Slice E: fires the state's per-cell GameEvents when playback crossed
        /// an event-bearing cell this tick. Runs after AnimationSystem, so the
        /// crossings come from the wrap-aware cumulative count
        /// <see cref="TrackProgress"/> just advanced — absolute position
        /// <c>(start, end]</c> maps to cells via modulo, so a cell fires exactly
        /// once per crossing, dwelling on it never re-fires, and loop
        /// wrap-around keeps firing on every pass.
        /// </summary>
        private void FireCellEvents(GameObject entity, AnimTreeComponent component, AnimTreeState state, PlaybackTrack track)
        {
            var advanced = track.LastAdvanced;
            track.LastAdvanced = 0; // consume: dwell ticks (no diff) must not re-fire
            if (advanced <= 0 || state.CellEvents.Count == 0)
                return;

            var frameCount = ResolveFrameCount(state, track);
            if (frameCount <= 0)
                return;

            var end = (long)track.FramesPlayed; // integral: FramesPlayed only accumulates whole frames
            var start = end - advanced;
            for (var absolute = start + 1; absolute <= end; absolute++)
            {
                var cellIndex = (int)(absolute % frameCount);
                foreach (var cellEvent in state.CellEvents)
                {
                    if (cellEvent.CellIndex != cellIndex)
                        continue;

                    cellEvent.Bind(ResolveTarget(cellEvent, component)).Invoke();
                }
            }
        }

        /// <summary>
        /// Cell-event targets follow <see cref="TimelineSystem.ResolveTarget"/>:
        /// Guid.Empty is the tree's own entity; anything else is looked up by
        /// Guid in the live scene (an unresolvable id binds null, and invoking
        /// that GameEvent is a safe no-op).
        /// </summary>
        private GameObject? ResolveTarget(AnimTreeCellEvent cellEvent, AnimTreeComponent component)
        {
            if (cellEvent.TargetGameObjectId == Guid.Empty)
                return component.gameObject;

            return ContextScene?.Entities.Find(cellEvent.TargetGameObjectId);
        }

        private void EvaluateTransitions(AnimTreeComponent component, AnimationComponent animation, AnimTreeState state, PlaybackTrack track)
        {
            var tree = track.Tree!;
            var frameCount = ResolveFrameCount(state, track);

            // TransitionsForEvaluation yields the state's own transitions plus
            // any-state edges (Slice D), ordered by descending priority; the
            // first satisfied one wins and only one transition runs per tick.
            foreach (var transition in tree.TransitionsForEvaluation(state.Id))
            {
                // An any-state edge aimed at the state we are already in would
                // re-enter it every tick — never satisfied.
                if (transition.IsAnyState &&
                    string.Equals(transition.ToStateId, state.Id, StringComparison.OrdinalIgnoreCase))
                    continue;

                var target = tree.FindState(transition.ToStateId);
                if (target is null)
                {
                    Utilities.Log.Warning($"[AnimTree] Transition from '{transition.FromStateId}' targets unknown state '{transition.ToStateId}' in '{track.TreePath}'.");
                    continue;
                }

                if (!HasTimeGateBeenReached(transition, animation, frameCount, track))
                    continue;
                if (!IsTriggerSatisfied(transition, component))
                    continue;
                if (!AreConditionsSatisfied(component, transition))
                    continue;

                if (!string.IsNullOrWhiteSpace(transition.Trigger))
                    component.PendingTriggers.Remove(transition.Trigger);

                EnterState(component, animation, target, track);
                return;
            }
        }

        /// <summary>
        /// Timer transitions (Slice D) replace exit time: when a timer is set
        /// above zero, the transition fires once the state has been active that
        /// long. Otherwise the authored exit-time fraction gates playback.
        /// </summary>
        private static bool HasTimeGateBeenReached(AnimTreeTransition transition, AnimationComponent animation, int frameCount, PlaybackTrack track)
        {
            var timer = transition.TimerSeconds;
            if (timer.HasValue && timer.Value > 0f)
                return track.TimeInSeconds >= timer.Value;

            var fraction = transition.ExitTimeFraction;
            if (fraction <= 0f)
                return true;

            if (frameCount > 0)
            {
                if (track.FramesPlayed / frameCount >= fraction)
                    return true;
                return false;
            }

            // Frame count unknown (sheet unresolved): only hard completion gates.
            return !animation.Playing && !animation.Loop;
        }

        private static bool IsTriggerSatisfied(AnimTreeTransition transition, AnimTreeComponent component) =>
            string.IsNullOrWhiteSpace(transition.Trigger) || component.PendingTriggers.Contains(transition.Trigger);

        /// <summary>
        /// Component-data conditions via cached-reflection getters (Slice D):
        /// every authored condition must hold, and anything unresolvable —
        /// component absent from the entity, unknown property, bad coercion —
        /// evaluates false rather than throwing.
        /// </summary>
        private static bool AreConditionsSatisfied(AnimTreeComponent component, AnimTreeTransition transition) =>
            AnimTreeConditionEvaluator.AreSatisfied(component.gameObject, transition.Conditions);

        /// <summary>
        /// Authored Frames win; empty means every cell of the state's sheet in
        /// row-major order — the same rule AnimationSystem applies.
        /// </summary>
        private int ResolveFrameCount(AnimTreeState state, PlaybackTrack track)
        {
            if (state.Frames.Count > 0)
                return state.Frames.Count;

            var sheet = EnsureSheet(state.SheetPath, track);
            if (sheet is null)
            {
                if (!track.WarnedNoSheet && !string.IsNullOrWhiteSpace(state.SheetPath))
                {
                    track.WarnedNoSheet = true;
                    Utilities.Log.Warning($"[AnimTree] No .sprsheet loaded for key '{state.SheetPath}'; exit-time fractions fall back to hard completion.");
                }
                return 0;
            }

            return Math.Max(0, sheet.Columns) * Math.Max(0, sheet.Rows);
        }

        private Spritesheet? EnsureSheet(string path, PlaybackTrack track)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;

            if (track.Sheet is not null && track.SheetPath == path)
                return track.Sheet;

            var sheet = SheetResolver?.Invoke(path) ?? LoadFromContent(path);
            if (sheet is null)
                return null;

            track.Sheet = sheet;
            track.SheetPath = path;
            return sheet;
        }

        private Spritesheet? LoadFromContent(string path)
        {
            // The live scene context is authoritative, mirroring AnimationSystem.
            var sheet = Spritesheet.TryLoad(_content, path, ContextScene?.Context);
            sheet?.LoadTexture(_content);
            return sheet;
        }

        private static string EntityName(AnimTreeComponent component) =>
            component.gameObject?.Name ?? "<unnamed>";
    }
}
